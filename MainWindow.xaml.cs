using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Astra.Services;
using Microsoft.Web.WebView2.Core;
using Shapes = System.Windows.Shapes;
using WebView2 = Microsoft.Web.WebView2.Wpf.WebView2;
using IOPath = System.IO.Path;

namespace Astra;

public partial class MainWindow : Window
{
    private sealed class BrowserTab
    {
        public Guid Id { get; } = Guid.NewGuid();
        public WebView2 View { get; set; } = null!;
        public CoreWebView2 Core => View.CoreWebView2;
        public bool CoreReady { get; set; }
        public Border TabVisual { get; set; } = null!;
        public Image FaviconImage { get; set; } = null!;
        public TextBlock FaviconGlyph { get; set; } = null!;
        public TextBlock TitleText { get; set; } = null!;
        public Button CloseButton { get; set; } = null!;
        public string Title { get; set; } = "Новая вкладка";
        public string Url { get; set; } = "";
        /// <summary>Изолированный профиль пространства (пусто — общий профиль).</summary>
        public string ContainerId { get; set; } = "";
        /// <summary>URL, который нужно открыть при ленивой инициализации фоновой вкладки.</summary>
        public string? PendingUrl { get; set; }
        /// <summary>Единая задача создания CoreWebView2 (защита от повторного запуска).</summary>
        public Task<bool>? InitTask { get; set; }
        public bool IsNewTab { get; set; } = true;
        public bool IsInternal { get; set; }
        public bool IsPrivate { get; set; }
        public bool IsSuspended { get; set; }
        public long BackgroundSince { get; set; }
        public bool IsLoading { get; set; }
        public bool IsClosed { get; set; }
        public bool Hovered { get; set; }
        public int BlockedCount { get; set; }
        public string DetectedLang { get; set; } = "";
        public string TranslateLang { get; set; } = "";
        public bool TranslateBusy { get; set; }
        /// <summary>Цвет интерфейса под сайт: theme-color текущего документа (#rrggbb) или null.</summary>
        public string? SiteThemeColor { get; set; }
        /// <summary>Родительская вкладка в дереве (для ссылок, открытых из другой вкладки).</summary>
        public Guid? ParentTabId { get; set; }
        /// <summary>Ветка вкладки свёрнута в боковом дереве.</summary>
        public bool TreeCollapsed { get; set; }
        /// <summary>Отмена фонового перевода при смене языка, показе оригинала или переходе.</summary>
        public CancellationTokenSource? TranslateCts { get; set; }
        public bool ReaderAvailable { get; set; }
        public bool ReaderActive { get; set; }
        // ── расширения, пароли и вкладки: состояние, привязанное к вкладке ──
        public bool IsMuted { get; set; }
        /// <summary>На вкладке реально воспроизводится звук (WebView2 IsDocumentPlayingAudio).</summary>
        public bool IsPlayingAudio { get; set; }
        /// <summary>Ручное «без звука» для конкретной вкладки (независимо от mute сайта).</summary>
        public bool ManualMute { get; set; }
        /// <summary>Id документ-скрипта с текущей конфигурацией защиты (cookie-баннеры, ping-маяки).</summary>
        public string? PrivacyConfigScriptId { get; set; }
        /// <summary>Id документ-скрипта с текущей картой горячих клавиш.</summary>
        public string? ShortcutScriptId { get; set; }
        /// <summary>Секрет вкладки для сообщений shortcut от внедрённого скрипта (страница его не читает).</summary>
        public string ShortcutToken { get; set; } = "";
        public bool IsPinned { get; set; }
        /// <summary>Id группы вкладок («острова»); пустая строка — вкладка вне группы.</summary>
        public string GroupId { get; set; } = "";
        public bool IsPipActive { get; set; }
        public Shapes.Path MuteIcon { get; set; } = null!;
        public Button MuteButton { get; set; } = null!;
        public ColumnDefinition FaviconColumn { get; set; } = null!;
        public ColumnDefinition TitleColumn { get; set; } = null!;
        public ColumnDefinition ActionsColumn { get; set; } = null!;
        public ColumnDefinition TreeColumn { get; set; } = null!;
        public Button TreeToggle { get; set; } = null!;
        public Shapes.Path TreeChevron { get; set; } = null!;
        public StackPanel ActionsPanel { get; set; } = null!;
        public string VaultSecret { get; set; } = "";
        public string? VaultScriptId { get; set; }
        public string? VaultBundle { get; set; }
        public string PendingVaultUser { get; set; } = "";
        public string PendingVaultPass { get; set; } = "";
        public string PendingVaultOrigin { get; set; } = "";
        public long PendingVaultAt { get; set; }
        public bool PendingVaultReshow { get; set; }
        public string? ExtScriptId { get; set; }
        public string? ExtBundle { get; set; }
        public SemaphoreSlim InjectionGate { get; } = new(1, 1);
        public double CurrentZoom { get; set; } = 1.0;
        public double LastAppliedZoom { get; set; } = 1.0;
        public long LastAppliedZoomAt { get; set; }
        public string RegionShotToken { get; set; } = "";
    }

    private readonly AppSettings _settings;
    private readonly string[] _startupArgs;
    private readonly List<string> _pendingExternalUrls = new();
    private bool _startupTabsDone;
    private readonly List<BrowserTab> _tabs = new();
    private readonly DownloadManager _downloads;
    private readonly DispatcherTimer _memTimer;
    private readonly DispatcherTimer _downloadsPushTimer;
    private BrowserTab? _activeTab;
    private CoreWebView2Environment? _env;
    // Изолированные профили рабочих пространств: одно окружение WebView2 на контейнер,
    // создаётся лениво при первой вкладке и переиспользуется до конца сеанса.
    private readonly Dictionary<string, CoreWebView2Environment> _containerEnvs = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _containerEnvGate = new(1, 1);
    private int _containerCdpSeq;
    private bool _initialized;
    private bool _isClosing;
    private bool _addressEditing;
    private bool _windowMinimized;
    private bool _isContentFullscreen;
    private bool _windowFullscreen;
    private WindowState _preFullscreenState = WindowState.Maximized;
    private bool _preFullscreenTopmost;
    private Rect _preFullscreenBounds;
    private bool _preFullscreenBoundsValid;
    private WeakReference<IInputElement>? _preFullscreenFocus;
    private ITaskbarList2? _taskbarList;
    private bool _taskbarFullscreenMarked;
    private bool _fsReasserting;
    private bool _settingsBroadcastQueued;
    private long _blockedTotal;
    private DoubleAnimation? _loadAnim;
    private bool _bookmarksBarShownApplied;
    private string _bookmarksBarModeApplied = "";

    private static bool QaOffscreen => Environment.GetEnvironmentVariable("ASTRA_QA_OFFSCREEN") == "1";

    private static readonly Regex HexColorRegex = new("^#[0-9a-fA-F]{6}$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions CamelOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly uint TaskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

    public MainWindow(string[]? args)
    {
        InitializeComponent();
        if (QaOffscreen)
        {
            // Автотесты: окно не перехватывает фокус и не мешает пользователю (см. qa-инструкции).
            ShowActivated = false;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            WindowState = WindowState.Normal;
            Left = 2100; Top = 20; Width = 1400; Height = 900;
        }
        _startupArgs = args ?? Array.Empty<string>();
        _settings = SettingsStore.Load();
        try { BookmarksStore.EnsureDefaults(); } catch { }
        _downloads = new DownloadManager(OnDownloadsChanged);
        _downloads.Completed += OnDownloadCompleted;
        InitDownloadsUpgrade();

        _memTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };
        _memTimer.Tick += (_, _) => { if (ResourcesPopup.IsOpen) RefreshResources(); };
        // Таймер ресурсов запускается только при открытом попапе (UpdateBackgroundTimers),
        // чтобы в простое окно не просыпалось каждые 1,8 с.

        _downloadsPushTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _downloadsPushTimer.Tick += (_, _) =>
        {
            _downloadsPushTimer.Stop();
            foreach (var t in _tabs.Where(t => !t.IsClosed && t.IsInternal && t.Url.Contains("view=downloads")))
                _ = PushInternalStateAsync(t);
        };
        InitPlusFeatures();
        InitWorkspaces();
        InitGxFeatures();
        InitMediaFeatures();
        InitOmnibox();
        InitGestures();
        InitSiteInfo();
        InitReadAloud();
        InitQrShare();
        InitPageContextMenu();
        InitTabGroups();
        InitTabPreviews();
        InitPrivacyFeatures();
        InitFeatures();
        InitSnowChrome();

        SourceInitialized += MainWindow_SourceInitialized;
        Loaded += MainWindow_Loaded;
        StateChanged += MainWindow_StateChanged;
        IsVisibleChanged += (_, _) => UpdateBackgroundActivity();
        Closing += MainWindow_Closing;
        try
        {
            if (Application.Current != null)
                Application.Current.SessionEnding += (_, _) => { try { BeginUncancellableCloseCleanup(); } catch { } };
        }
        catch { }
        // В полноэкранном видео окно должно быть поверх панели задач; при потере фокуса
        // (Alt+Tab) уступаем место другим окнам и снова поднимаемся при возврате.
        Activated += (_, _) =>
        {
            if (!_isContentFullscreen) return;
            ApplyFullscreenZOrder(true);
            ApplyTaskbarFullscreen(true);
        };
        Deactivated += (_, _) =>
        {
            if (!_isContentFullscreen) return;
            // Уступаем панель задач и z-order при Alt+Tab; при возврате активации
            // полноэкранный слой поднимается заново (см. Activated выше).
            ApplyTaskbarFullscreen(false);
            ApplyFullscreenZOrder(_preFullscreenTopmost);
        };
        AddressBox.PreviewMouseLeftButtonDown += AddressBox_PreviewMouseLeftButtonDown;
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        ResourcesPopup.Closed += (_, _) => UpdateBackgroundTimers();
        InitPopupMotion();
        InitPopupToggles();

        ApplyDensity();
        ApplyChromeTheme();
        ApplyAppIcon();
        UpdateWindowStateUi();
        UpdateShieldUi();
        UpdateDownloadsUi();
        ApplyBookmarksBarVisibility(false);
        ApplyVerticalTabs(false);
        ApplyToolbarVisibility();
        ApplySidebar(false);
        UpdateReadingUi();
    }

    // ───────────────────────────── окно и Win32 ─────────────────────────────

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor, rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr hObject);

    // ITaskbarList2: сообщает оболочке Windows, что окно полноэкранное. Без этого панель задач
    // может оставаться поверх полноэкранного видео.
    [ComImport, Guid("56FDF344-FD6D-11D0-958A-006097C9A090")]
    private class TaskbarListCoClass { }

    [ComImport, Guid("602D4995-B13A-429b-A66E-1935E44F4317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList2
    {
        [PreserveSig] int HrInit();
        [PreserveSig] int AddTab(IntPtr hwnd);
        [PreserveSig] int DeleteTab(IntPtr hwnd);
        [PreserveSig] int ActivateTab(IntPtr hwnd);
        [PreserveSig] int SetActiveAlt(IntPtr hwnd);
        [PreserveSig] int MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fFullscreen);
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        var source = (HwndSource?)PresentationSource.FromVisual(this);
        source?.AddHook(WndProc);
        ApplyAppIcon();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Оконная процедура вызывается из нативного кода: исключение не должно вылетать наружу.
        try
        {
            const int WM_APPCOMMAND = 0x0319;
            if (msg == WM_APPCOMMAND)
            {
                HandleMediaAppCommand(lParam, ref handled);
                return IntPtr.Zero;
            }
            if (TaskbarCreatedMessage != 0 && msg == (int)TaskbarCreatedMessage)
            {
                // Проводник перезапустился — разметка полноэкранного окна сброшена, повторяем.
                if (_isContentFullscreen)
                    Dispatcher.BeginInvoke(new Action(ReassertFullscreenWindow), DispatcherPriority.Input);
                return IntPtr.Zero;
            }
            // Смена разрешения/DPI/монитора во время полноэкранного видео: заново
            // растягиваем окно на актуальный монитор и подтверждаем полноэкранную разметку.
            if (_isContentFullscreen && !_fsReasserting &&
                (msg == 0x007E /* WM_DISPLAYCHANGE */ || msg == 0x02E0 /* WM_DPICHANGED */))
            {
                Dispatcher.BeginInvoke(new Action(ReassertFullscreenWindow), DispatcherPriority.Input);
            }
            const int WM_GETMINMAXINFO = 0x0024;
            if (_isContentFullscreen && !_fsReasserting && (msg == 0x0047 /* WM_WINDOWPOSCHANGED */ || msg == 0x0006 /* WM_ACTIVATE */ || msg == 0x001C /* WM_ACTIVATEAPP */))
            {
                // Другие окна/оболочка могут переставить z-order — возвращаем полноэкранный слой поверх панели задач.
                // При деактивации (Alt+Tab) z-order не навязываем обратно: окно уступает место другим приложениям.
                Dispatcher.BeginInvoke(new Action(ReassertFullscreenWindow), DispatcherPriority.Input);
            }
            if (msg == WM_GETMINMAXINFO)
            {
                try
                {
                    var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                    var monitor = MonitorFromWindow(hwnd, 2);
                    var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                    if (GetMonitorInfo(monitor, ref info))
                    {
                        if (_windowFullscreen)
                        {
                            // Полноэкранное видео (HTML5 fullscreen): занимаем весь монитор, включая панель задач,
                            // чтобы 16:9-видео заполняло экран без чёрных полос.
                            mmi.ptMaxPosition.X = 0;
                            mmi.ptMaxPosition.Y = 0;
                            mmi.ptMaxSize.X = info.rcMonitor.Right - info.rcMonitor.Left;
                            mmi.ptMaxSize.Y = info.rcMonitor.Bottom - info.rcMonitor.Top;
                        }
                        else
                        {
                            // Обычное разворачивание — ровно в рабочую область монитора, не перекрывая панель задач.
                            mmi.ptMaxPosition.X = info.rcWork.Left - info.rcMonitor.Left;
                            mmi.ptMaxPosition.Y = info.rcWork.Top - info.rcMonitor.Top;
                            mmi.ptMaxSize.X = info.rcWork.Right - info.rcWork.Left;
                            mmi.ptMaxSize.Y = info.rcWork.Bottom - info.rcWork.Top;
                        }
                        mmi.ptMinTrackSize.X = (int)MinWidth;
                        mmi.ptMinTrackSize.Y = (int)MinHeight;
                        Marshal.StructureToPtr(mmi, lParam, true);
                        handled = true;
                    }
                }
                catch (Exception ex)
                {
                    App.Log("WM_GETMINMAXINFO: " + ex.Message);
                }
            }
            return IntPtr.Zero;
        }
        catch (Exception ex)
        {
            try { App.Log("WNDPROC 0x" + msg.ToString("X") + ": " + ex.GetType().Name + ": " + ex.Message); } catch { }
            return IntPtr.Zero;
        }
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_initialized) return;
        _initialized = true;

        if (QaOffscreen)
        {
            WindowState = WindowState.Normal;
            Left = 2100; Top = 20; Width = 1400; Height = 900;
        }
        else
        {
            WindowState = WindowState.Maximized;
        }
        UpdateWindowStateUi();

        try
        {
            _env = await CreateWebViewEnvironmentAsync(SettingsStore.WebViewDataDir, 0);
        }
        catch (Exception ex)
        {
            App.Log("WEBVIEW2 ENV ERROR: " + ex);
            ShowFatal("Не удалось запустить WebView2 Runtime.\nУстановите Microsoft Edge WebView2 Runtime и перезапустите ASTRA.");
            return;
        }

        await StartInitialTabsAsync();
        _startupTabsDone = true;
        try { FlushPendingExternalUrls(); } catch (Exception ex) { App.Log("FORWARD FLUSH: " + ex.Message); }
        try { OnLoadedFeatures(); } catch (Exception ex) { App.Log("FEATURES LOADED: " + ex.Message); }
        try { UpdateBackgroundActivity(); MaybeRunHousekeeping(); } catch { }
    }

    private void ShowFatal(string message)
    {
        ContentHost.Children.Clear();
        ContentHost.Children.Add(new TextBlock
        {
            Text = message,
            Foreground = (Brush)FindResource("Text2Brush"),
            FontSize = 15,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(32),
            MaxWidth = 560
        });
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        if (!_initialized) return;
        _windowMinimized = WindowState == WindowState.Minimized;
        UpdateWindowStateUi();
        PauseActiveLiving(_windowMinimized);
        RefreshSnowChrome();
        UpdateBackgroundActivity();
    }

    private void UpdateWindowStateUi()
    {
        var max = WindowState == WindowState.Maximized;
        MaxIconPath.Data = Geometry.Parse(max
            ? "M3.8,2.2 H9.8 V8.2 M2.2,3.8 H8.2 V9.8 H2.2 Z"
            : "M1.5,1.5 H10.5 V10.5 H1.5 Z");
        MaxBtn.ToolTip = max ? "Восстановить" : "Развернуть";
        WindowBorder.BorderThickness = (max || _isContentFullscreen) ? new Thickness(0) : new Thickness(1);
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            e.Handled = true;
            return;
        }
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { /* окно могло потерять захват мыши */ }
        }
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        UpdateWindowStateUi();
    }

    private void MinBtn_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaxBtn_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // «Очистка при выходе»: один раз откладываем закрытие, асинхронно удаляем выбранные данные
        // (cookies/данные сайтов, кэш, история) и затем закрываемся окончательно.
        if (_settings.ClearOnExit && !_closeCleanupDone && HasClearOnExitWork())
        {
            e.Cancel = true;
            _isClosing = true;
            if (!_closeCleanupStarted)
            {
                _closeCleanupStarted = true;
                try { _gxTimer?.Stop(); _memTimer.Stop(); } catch { }
                App.Log("CLEAR ON EXIT start");
                _ = RunClearOnExitBeforeCloseAsync();
            }
            return;
        }
        _isClosing = true;
        _closeCleanupDone = true;
        SaveNotesNow();
        try { CleanupFeatures(); } catch { }
        try { _downloads.Flush(); _downloadsPushTimer.Stop(); } catch { }
        try { _gxTimer?.Stop(); _memTimer.Stop(); } catch { }
        PersistSession();
        foreach (var tab in _tabs.ToList())
        {
            tab.IsClosed = true;
            try { DisposeTabView(tab.View); } catch { /* при закрытии окна это уже не важно */ }
        }
        _tabs.Clear();
        _activeTab = null;
    }

    /// <summary>
    /// Вызов обработчика события WebView2 с перехватом исключений: ошибка не должна
    /// вылетать обратно в нативный код WebView2 (это может привести к FailFast).
    /// </summary>
    private static void SafeWebViewEvent(BrowserTab tab, string name, Action action)
    {
        if (tab.IsClosed) return;
        try { action(); }
        catch (Exception ex)
        {
            try { App.Log("WEBVIEW EVENT " + name + ": " + ex.GetType().Name + ": " + ex.Message); } catch { }
        }
    }

    /// <summary>Снимает WebView2 с дерева и освобождает на UI-потоке, не допуская падения финализатора.</summary>
    private void DisposeTabView(WebView2? view)
    {
        if (view == null) return;
        try { (view.Parent as Panel)?.Children.Remove(view); } catch { }
        try { ContentHost.Children.Remove(view); } catch { }
        try
        {
            view.Dispose();
        }
        catch (Exception ex)
        {
            try { App.Log("VIEW DISPOSE: " + ex.GetType().Name + ": " + ex.Message); } catch { }
            try { GC.SuppressFinalize(view); } catch { }
        }
    }

    // ───────────────────────────── тема хрома ─────────────────────────────

    private static Color Hex(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));

    private void SetBrush(string key, Color color) => Resources[key] = new SolidColorBrush(color);

    private void ApplyChromeTheme()
    {
        var accent = Hex(_settings.Accent);
        var light = _settings.Theme == "light";
        var amoled = _settings.Theme == "amoled";

        Color bg, border, tabActive, hover, press, surface, surface2, panel, content, text, text2, muted, faint, tabActiveText, tabInactiveText, addressBg, accentInk;
        if (light)
        {
            bg = Hex("#f5f5f4"); border = Hex("#d8d8d4"); tabActive = Hex("#ffffff"); hover = Hex("#ecece9"); press = Hex("#e1e1dd");
            surface = Hex("#ffffff"); surface2 = Hex("#f4f4f2"); panel = Hex("#ffffff"); content = Hex("#ffffff");
            text = Hex("#181817"); text2 = Hex("#444440"); muted = Hex("#6e6e68"); faint = Hex("#9c9c95");
            tabActiveText = Hex("#161615"); tabInactiveText = Hex("#6a6a64"); addressBg = Hex("#ffffff");
            accentInk = Mix(accent, Hex("#1c1710"), 0.50);
        }
        else if (amoled)
        {
            bg = Hex("#050504"); border = Hex("#201e1a"); tabActive = Hex("#0f0e0c"); hover = Hex("#151411"); press = Hex("#1e1c18");
            surface = Hex("#0b0a09"); surface2 = Hex("#131210"); panel = Hex("#080807"); content = Hex("#000000");
            text = Hex("#f3f0e9"); text2 = Hex("#bdb7aa"); muted = Hex("#898377"); faint = Hex("#575248");
            tabActiveText = Hex("#f3f0e9"); tabInactiveText = Hex("#898377"); addressBg = Hex("#0e0d0b");
            accentInk = accent;
        }
        else
        {
            bg = Hex("#10100e"); border = Hex("#24221e"); tabActive = Hex("#1a1916"); hover = Hex("#1d1b18"); press = Hex("#26231e");
            surface = Hex("#161512"); surface2 = Hex("#1f1d19"); panel = Hex("#151412"); content = Hex("#0e0e0c");
            text = Hex("#f0ede6"); text2 = Hex("#bfb9ae"); muted = Hex("#8b8579"); faint = Hex("#5b564d");
            tabActiveText = Hex("#f0ede6"); tabInactiveText = Hex("#918b80"); addressBg = Hex("#171614");
            accentInk = accent;
        }

        if (_settings.SiteThemeColor && _siteThemeHex != null && HexColorRegex.IsMatch(_siteThemeHex))
        {
            var tint = Hex(_siteThemeHex);
            accent = tint;
            accentInk = light ? Mix(tint, Hex("#1c1710"), 0.50) : tint;
            TintChromeForSite(tint, light, amoled, ref bg, ref border, ref tabActive, ref hover, ref press, ref surface, ref surface2, ref panel, ref addressBg);
        }

        SetBrush("ChromeBg", bg); SetBrush("ChromeBorder", border); SetBrush("TabActiveBrush", tabActive);
        SetBrush("HoverBrush", hover); SetBrush("PressBrush", press); SetBrush("SurfaceBrush", surface);
        SetBrush("Surface2Brush", surface2); SetBrush("PanelBg", panel); SetBrush("ContentBg", content);
        SetBrush("TextBrush", text); SetBrush("Text2Brush", text2); SetBrush("MutedBrush", muted); SetBrush("FaintBrush", faint);
        SetBrush("TabTextActiveBrush", tabActiveText); SetBrush("TabTextInactiveBrush", tabInactiveText);
        SetBrush("AddressBgBrush", addressBg); SetBrush("AccentBrush", light ? accentInk : accent); SetBrush("AccentInkBrush", accentInk);
        SetBrush("AccentButtonTextBrush", light ? Hex("#ffffff") : Hex("#1c1710"));

        // Иконка переключения темы: в светлой теме — луна, в тёмной — солнце.
        if (light)
            ThemeIconPath.Data = Geometry.Parse("M13.1,9.9 A5.5,5.5 0 0 1 6.1,2.9 A5.8,5.8 0 1 0 13.1,9.9 Z");
        else
            ThemeIconPath.Data = Geometry.Parse("M8,4.6 A3.4,3.4 0 1 1 7.99,4.6 M8,1.2 V2.4 M8,13.6 V14.8 M1.2,8 H2.4 M13.6,8 H14.8 M3.2,3.2 L4.05,4.05 M11.95,11.95 L12.8,12.8 M12.8,3.2 L11.95,4.05 M4.05,11.95 L3.2,12.8");

        RefreshTabStripOrder();
        UpdateShieldUi();
        UpdateBookmarksBarItems();
        UpdateTranslateUi();
        UpdateBookmarkUi();
        UpdateDownloadsUi();
        UpdateLockUi();
        try { PushGestureSettingsToAllTabs(); } catch { }
    }

    // ───────────────────────────── вкладки и WebView2 ─────────────────────────────

    private string NewTabUrl() => AddressResolver.BuildNewTabUrl(_settings);
    private string NewTabSettingsUrl() => AddressResolver.AppendQuery(NewTabUrl(), "panel=settings");
    private static string InternalUrl(string view) => AddressResolver.InternalUrl(view);

    private static bool IsAstraUrl(string? url) => AddressResolver.IsAstraUri(url) || AddressResolver.IsLegacyNewTab(url);

    private static bool IsNewTabUrl(string? url) => AddressResolver.IsNewTabUri(url) || AddressResolver.IsLegacyNewTab(url);

    /// <summary>Внутренняя страница ошибки WebView2: не заменяем ею адрес вкладки.</summary>
    private static bool IsWebErrorPageUrl(string? url) =>
        !string.IsNullOrEmpty(url) &&
        (url.StartsWith("chrome-error://", StringComparison.OrdinalIgnoreCase) ||
         url.StartsWith("edge-error://", StringComparison.OrdinalIgnoreCase));

    private static string InternalTitle(string url)
    {
        if (url.Contains("view=history", StringComparison.OrdinalIgnoreCase)) return "История";
        if (url.Contains("view=downloads", StringComparison.OrdinalIgnoreCase)) return "Загрузки";
        if (url.Contains("view=bookmarks", StringComparison.OrdinalIgnoreCase)) return "Закладки";
        if (url.Contains("view=reading", StringComparison.OrdinalIgnoreCase)) return "Список для чтения";
        if (url.Contains("view=clear", StringComparison.OrdinalIgnoreCase)) return "Очистка данных";
        if (url.Contains("view=extensions", StringComparison.OrdinalIgnoreCase)) return "Расширения";
        if (url.Contains("view=passwords", StringComparison.OrdinalIgnoreCase)) return "Пароли";
        if (url.Contains("view=import", StringComparison.OrdinalIgnoreCase)) return "Импорт данных";
        return "ASTRA";
    }

    private static string AssetFolder()
    {
        var dir = IOPath.Combine(AppContext.BaseDirectory, "Assets");
        if (File.Exists(IOPath.Combine(dir, "newtab.html"))) return dir;
        var alt = IOPath.GetFullPath(IOPath.Combine(AppContext.BaseDirectory, "..", "..", "..", "Assets"));
        return Directory.Exists(alt) ? alt : dir;
    }

    /// <summary>Открывает URL, переданные вторым экземпляром ASTRA (клик по ссылке при выбранном браузере по умолчанию).</summary>
    public void OpenExternalUrls(IEnumerable<string> rawArgs)
    {
        var urls = rawArgs
            .Where(a => !string.IsNullOrWhiteSpace(a) && !a.StartsWith("--", StringComparison.Ordinal))
            .ToList();
        if (urls.Count == 0) return;
        if (!_startupTabsDone || _env == null)
        {
            _pendingExternalUrls.AddRange(urls);
            return;
        }
        OpenExternalUrlsNow(urls);
    }

    private void OpenExternalUrlsNow(IEnumerable<string> urls)
    {
        var newTabUrl = NewTabUrl();
        foreach (var u in urls)
        {
            var resolved = AddressResolver.ResolveExternal(u, newTabUrl) ?? newTabUrl;
            _ = CreateTabAsync(resolved, activate: true);
        }
    }

    private void FlushPendingExternalUrls()
    {
        if (_pendingExternalUrls.Count == 0) return;
        var urls = new List<string>(_pendingExternalUrls);
        _pendingExternalUrls.Clear();
        OpenExternalUrlsNow(urls);
    }

    private async Task StartInitialTabsAsync()
    {
        var newTabUrl = NewTabUrl();
        var cliUrls = _startupArgs
            .Where(a => !string.IsNullOrWhiteSpace(a) && !a.StartsWith("--", StringComparison.Ordinal))
            .ToList();

        if (cliUrls.Count > 0)
        {
            for (var i = 0; i < cliUrls.Count; i++)
                await CreateTabAsync(AddressResolver.ResolveExternal(cliUrls[i], newTabUrl) ?? newTabUrl, activate: i == cliUrls.Count - 1);
            EnsureSomeTab();
            return;
        }

        if (await RestoreStartupWorkspacesAsync(newTabUrl))
        {
            EnsureSomeTab();
            return;
        }

        await CreateTabAsync(newTabUrl, activate: true);
        EnsureSomeTab();
    }

    private void EnsureSomeTab()
    {
        if (_tabs.Count == 0 && _env != null && !_isClosing)
            _ = CreateTabAsync(NewTabUrl(), activate: true);
        else if (_tabs.Count > 0 && _activeTab == null)
            SetActiveTab(_tabs[0], true);
    }

    private async Task<BrowserTab?> CreateTabAsync(string url, bool activate, bool isPrivate = false, string? groupId = null, bool ephemeral = false, BrowserTab? opener = null)
    {
        if (_isClosing || _env == null) return null;

        var isNewTab = IsNewTabUrl(url);
        var isInternal = AddressResolver.IsInternalUri(url);
        var tab = new BrowserTab
        {
            Url = url,
            ContainerId = isPrivate ? "" : ActiveContainerId(),
            PendingUrl = url,
            IsNewTab = isNewTab,
            IsInternal = isInternal,
            IsPrivate = isPrivate,
            BackgroundSince = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Title = isNewTab ? "Новая вкладка" : (isInternal ? InternalTitle(url) : "Загрузка…")
        };
        // Временную вкладку (Комета) помечаем до активации: SetActiveTab сразу сохраняет сессию.
        if (ephemeral) _ephemeralFeatureTabs.Add(tab.Id);
        BuildTabVisual(tab);
        _tabs.Add(tab);
        if (opener != null) AttachTabToTree(tab, opener);
        if (!string.IsNullOrEmpty(groupId) && !isPrivate)
        {
            var group = FindTabGroup(groupId);
            if (group != null)
            {
                group.Collapsed = false;
                tab.GroupId = group.Id;
                PlaceTabAfterGroup(tab, group.Id);
            }
        }
        if (!_suppressTabStripRefresh) RefreshTabStripOrder();

        var view = new SafeWebView2 { Visibility = Visibility.Collapsed, Focusable = true };
        try { view.DefaultBackgroundColor = _settings.Theme == "light" ? System.Drawing.Color.FromArgb(255, 255, 255, 255) : (_settings.Theme == "amoled" ? System.Drawing.Color.FromArgb(255, 0, 0, 0) : System.Drawing.Color.FromArgb(255, 14, 14, 12)); } catch { }
        tab.View = view;
        view.GotFocus += (_, _) => SafeWebViewEvent(tab, "GotFocus", () => OnTabViewGotFocus(tab));
        ContentHost.Children.Add(view);

        UpdateTabVisual(tab);
        if (activate) SetActiveTab(tab, false);
        UpdateWindowTitle();

        if (!activate)
        {
            // Фоновая вкладка: контрол и визуальная вкладка уже готовы, а CoreWebView2
            // (процесс рендерера, сеть, скрипты) создаётся при первом открытии вкладки.
            return tab;
        }

        var ok = await EnsureTabInitializedAsync(tab);
        return ok ? tab : null;
    }

    private async Task ConfigureCoreAsync(BrowserTab tab, CoreWebView2 core)
    {
        var s = core.Settings;
        s.AreDevToolsEnabled = true;
        s.AreDefaultContextMenusEnabled = true;
        s.IsStatusBarEnabled = false;
        s.IsSwipeNavigationEnabled = false;
        s.IsZoomControlEnabled = true;
        s.AreBrowserAcceleratorKeysEnabled = true;
        s.IsBuiltInErrorPageEnabled = true;
        s.IsPasswordAutosaveEnabled = true;
        s.IsGeneralAutofillEnabled = true;
        s.IsWebMessageEnabled = true;
        s.IsScriptEnabled = true;

        core.SetVirtualHostNameToFolderMapping(AddressResolver.NewTabVirtualHost, AssetFolder(), CoreWebView2HostResourceAccessKind.Allow);

        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) => SafeWebViewEvent(tab, "WebResourceRequested", () => OnWebResourceRequested(tab, core, e));
        core.NavigationStarting += (_, e) => SafeWebViewEvent(tab, "NavigationStarting", () => OnNavigationStarting(tab, e));
        core.SourceChanged += (_, e) => SafeWebViewEvent(tab, "SourceChanged", () => OnSourceChanged(tab, e));
        core.NavigationCompleted += (_, e) => SafeWebViewEvent(tab, "NavigationCompleted", () => OnNavigationCompleted(tab, e));
        core.DocumentTitleChanged += (_, _) => SafeWebViewEvent(tab, "DocumentTitleChanged", () => OnDocumentTitleChanged(tab));
        core.FaviconChanged += (_, _) => SafeWebViewEvent(tab, "FaviconChanged", () =>
        {
            if (!tab.IsNewTab && !tab.IsInternal) _ = TryLoadFaviconAsync(tab);
        });
        core.HistoryChanged += (_, _) => SafeWebViewEvent(tab, "HistoryChanged", () => OnHistoryChanged(tab));
        core.NewWindowRequested += (_, e) => SafeWebViewEvent(tab, "NewWindowRequested", () => OnNewWindowRequested(tab, e));
        core.ContainsFullScreenElementChanged += (_, _) => SafeWebViewEvent(tab, "ContainsFullScreenElementChanged", () =>
        {
            if (!tab.IsClosed && ReferenceEquals(tab, _activeTab))
                SetContentFullscreen(tab.Core.ContainsFullScreenElement);
        });
        core.WebMessageReceived += (_, e) => SafeWebViewEvent(tab, "WebMessageReceived", () => OnWebMessageReceived(tab, e));
        core.PermissionRequested += (_, e) => SafeWebViewEvent(tab, "PermissionRequested", () => OnPermissionRequested(tab, e));
        core.ProcessFailed += (_, e) => SafeWebViewEvent(tab, "ProcessFailed", () => OnCoreProcessFailed(tab, e));
        try { core.LaunchingExternalUriScheme += (_, e) => SafeWebViewEvent(tab, "LaunchingExternalUriScheme", () => OnLaunchingExternalUriScheme(tab, e)); } catch { }

        _downloads.Attach(core,
            () => (!tab.IsClosed && !tab.IsNewTab && !tab.IsInternal && !tab.IsPrivate && !IsEphemeralFeatureTab(tab) ? tab.Url : ""),
            () => tab.IsPrivate || IsEphemeralFeatureTab(tab) ? "" : tab.ContainerId,
            () => tab.IsPrivate || IsEphemeralFeatureTab(tab));
        core.ContextMenuRequested += (_, e) => SafeWebViewEvent(tab, "ContextMenuRequested", () => OnPageContextMenuRequested(tab, e));
        try { tab.IsMuted = core.IsMuted; } catch { }
        core.IsMutedChanged += (_, _) => SafeWebViewEvent(tab, "IsMutedChanged", () => OnTabMutedChanged(tab));
        try { tab.IsPlayingAudio = core.IsDocumentPlayingAudio; } catch { }
        core.IsDocumentPlayingAudioChanged += (_, _) => SafeWebViewEvent(tab, "IsDocumentPlayingAudioChanged", () => OnTabAudioPlayingChanged(tab));
        core.FrameCreated += (_, e) => SafeWebViewEvent(tab, "FrameCreated", () => AttachTabFrame(tab, e.Frame));
        await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserScripts.InitScript);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserScripts.RegionScript);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserScripts.ThemeColorScript);
        await InstallShortcutScriptAsync(tab);
        await ApplyTabInjectionsAsync(tab);
        await ConfigureFeatureCoreAsync(tab, core);
        await InitCorePrivacyAsync(tab);
        ApplyTabMute(tab);
    }

    private void NavigateTab(BrowserTab tab, string url)
    {
        if (tab.IsClosed) return;
        if (!tab.CoreReady)
        {
            // Вкладка ещё не инициализирована (фоновая/ленивая): запоминаем адрес и
            // запускаем создание CoreWebView2, если вкладка активна.
            tab.Url = url;
            tab.IsNewTab = IsNewTabUrl(url);
            tab.IsInternal = AddressResolver.IsInternalUri(url);
            tab.PendingUrl = url;
            if (ReferenceEquals(tab, _activeTab))
            {
                _ = EnsureTabInitializedAsync(tab);
                if (!_addressEditing) UpdateAddressFromTab();
            }
            return;
        }
        try
        {
            tab.Url = url;
            tab.IsNewTab = IsNewTabUrl(url);
            tab.IsInternal = AddressResolver.IsInternalUri(url);
            if (ReferenceEquals(tab, _activeTab) && !_addressEditing) UpdateAddressFromTab();
            tab.Core.Navigate(url);
        }
        catch (Exception ex)
        {
            App.Log("NAVIGATE ERROR: " + ex.Message);
        }
    }

    private void SetActiveTab(BrowserTab tab, bool focusContent)
    {
        if (tab.IsClosed) return;
        EnsureTabGroupExpanded(tab);
        EnsureTabTreeVisible(tab);
        if (!tab.CoreReady && tab.InitTask == null) _ = EnsureTabInitializedAsync(tab);
        if (ReferenceEquals(_activeTab, tab))
        {
            UpdateTabsUi();
            if (focusContent) FocusTabContentSoon(tab);
            return;
        }

        if (IsSplitActive && !ReferenceEquals(tab, _splitLeft) && !ReferenceEquals(tab, _splitRight))
            ExitSplitScreen();

        var prev = _activeTab;
        _activeTab = tab;

        if (prev != null && !prev.IsClosed)
        {
            var keepPrevVisible = IsSplitActive &&
                ((ReferenceEquals(prev, _splitLeft) && ReferenceEquals(tab, _splitRight)) ||
                 (ReferenceEquals(prev, _splitRight) && ReferenceEquals(tab, _splitLeft)));
            if (prev.View != null && !keepPrevVisible) prev.View.Visibility = Visibility.Collapsed;
            if (prev.CoreReady && !keepPrevVisible) _ = ExecuteScriptSafe(prev, "window.__astraPauseParticles && window.__astraPauseParticles(true);");
        }

        if (tab.View != null) tab.View.Visibility = Visibility.Visible;
        if (IsSplitActive) ApplySplitLayout();
        if (tab.CoreReady)
        {
            try
            {
                if (tab.IsSuspended || tab.Core.IsSuspended)
                {
                    tab.Core.Resume();
                    tab.IsSuspended = false;
                    SetTabMemoryTarget(tab, CoreWebView2MemoryUsageTargetLevel.Normal);
                    App.Log("WAKE tab=" + tab.Id);
                    UpdateTabVisual(tab);
                    _ = ApplyForceDarkAfterNavigationAsync(tab);
                    _ = ApplyNightModeAfterNavigationAsync(tab);
                }
            }
            catch { tab.IsSuspended = false; }
        }
        if (tab.CoreReady && !ShouldPauseNewTabParticles(tab))
            _ = ExecuteScriptSafe(tab, "window.__astraPauseParticles && window.__astraPauseParticles(false);");

        CloseFindPopup(false);
        if (TabSearchPopup.IsOpen) TabSearchPopup.IsOpen = false;
        if (QuickCommandsPopup != null && QuickCommandsPopup.IsOpen) QuickCommandsPopup.IsOpen = false;
        if (VideoSpeedPopup != null && VideoSpeedPopup.IsOpen) VideoSpeedPopup.IsOpen = false;
        if (GesturesPopup != null && GesturesPopup.IsOpen) GesturesPopup.IsOpen = false;
        CloseOmnibox();
        HideSiteInfoPopup();
        HideReadAloudPopup();
        HideQrPopup();
        HideLinkPreview();
        HideTabPreview();
        try { ClosePeek(focusBack: false); } catch { }
        // Полноэкранный элемент принадлежит конкретной вкладке: при переходе на вкладку
        // без него выходим из полноэкранного режима, а если новая вкладка уже развёрнута
        // каким-то плеером — остаёмся/входим в него без мигания панелями.
        var nextFullscreen = false;
        if (tab.CoreReady) { try { nextFullscreen = tab.Core.ContainsFullScreenElement; } catch { } }
        SetContentFullscreen(nextFullscreen);
        _addressEditing = false;
        // Перерисовываем только две затронутые вкладки, а не все сразу — переключение плавнее.
        if (prev != null && !prev.IsClosed) UpdateTabVisual(prev);
        UpdateTabVisual(tab);
        UpdateAddressFromTab();
        UpdateNavButtons();
        UpdateWindowTitle();
        UpdateLoadingUi();
        UpdateShieldUi();
        UpdateTranslateUi();
        UpdateBookmarkUi();
        ApplyBookmarksBarVisibility(false);
        UpdateReadingUi();
        UpdateGxUi();
        UpdateMediaUi();
        UpdateReadAloudUi();
        UpdateLockUi();
        OnActiveTabChangedGx(prev, tab);
        OnActiveTabChangedFeatures(prev, tab);
        SyncActiveSiteTint();
        if (tab.IsInternal) _ = PushInternalStateAsync(tab);
        if (tab.IsNewTab) _ = ApplyNewTabStateAsync(tab);
        try { tab.TabVisual.BringIntoView(); } catch { }
        PersistSession();
        if (focusContent) FocusTabContentSoon(tab);
    }

    private void SetContentFullscreen(bool on)
    {
        if (_isContentFullscreen == on) return;
        if (on && IsSplitActive) ExitSplitScreen();
        _isContentFullscreen = on;
        ApplyContentFullscreenWindow(on);
        TitleRow.Height = new GridLength(on ? 0 : _densityTitleRow);
        ToolRow.Height = new GridLength(on ? 0 : _densityToolRow);
        ApplyBookmarksBarVisibility(false);
        ApplyVerticalTabs(false);
        ApplySidebar(false);
        ApplyNotesLayout(false);
        WindowBorder.BorderThickness = (on || WindowState == WindowState.Maximized) ? new Thickness(0) : new Thickness(1);
        if (on)
        {
            MenuPopup.IsOpen = false;
            CloseFindPopup(false);
            if (TabSearchPopup.IsOpen) TabSearchPopup.IsOpen = false;
            if (TabContextPopup.IsOpen) TabContextPopup.IsOpen = false;
            if (WorkspacePopup.IsOpen) WorkspacePopup.IsOpen = false;
            if (ClosedTabsPopup.IsOpen) ClosedTabsPopup.IsOpen = false;
            if (VideoSpeedPopup.IsOpen) VideoSpeedPopup.IsOpen = false;
            if (GesturesPopup != null && GesturesPopup.IsOpen) GesturesPopup.IsOpen = false;
            CloseOmnibox();
            HideSiteInfoPopup();
            HideReadAloudPopup();
            HideQrPopup();
            HideLinkPreview();
            HideTabPreview();
            try { ClosePeek(); } catch { }
            if (TabContextPopup != null && TabContextPopup.IsOpen) TabContextPopup.IsOpen = false;
            if (GroupEditPopup != null && GroupEditPopup.IsOpen) GroupEditPopup.IsOpen = false;
        }
    }

    /// <summary>
    /// Надёжно поднимает окно над панелью задач (или возвращает обычный z-order).
    /// Одного WPF-свойства Topmost недостаточно: при смене геометрии/состояния окна
    /// WPF может сбросить WS_EX_TOPMOST, а после активации окна с WebView2 Windows
    /// выстраивает рядом служебные IME-окна (Default IME, MSCTFIME UI, CiceroUIWndFrame),
    /// из-за чего первый SetWindowPos(HWND_TOPMOST) может не сработать. В этом случае
    /// нормализуем z-order через HWND_NOTOPMOST и повторяем HWND_TOPMOST.
    /// </summary>
    private void ApplyFullscreenZOrder(bool topmost)
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (Topmost != topmost) Topmost = topmost;
            if (hwnd == IntPtr.Zero) return;

            const uint flags = 0x0001 /* SWP_NOSIZE */ | 0x0002 /* SWP_NOMOVE */ | 0x0010 /* SWP_NOACTIVATE */;
            bool IsTopmostHwnd() => (GetWindowLongPtr(hwnd, -20).ToInt64() & 8 /* WS_EX_TOPMOST */) != 0;

            if (topmost)
            {
                if (!IsTopmostHwnd())
                {
                    SetWindowPos(hwnd, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, flags);
                    if (!IsTopmostHwnd()) App.Log("FULLSCREEN TOPMOST delayed");
                }
                if (!IsTopmostHwnd())
                {
                    // Первый HWND_TOPMOST не сработал (окно осталось в обычном слое под панелью задач).
                    // Нормализуем z-order через HWND_NOTOPMOST и повторяем — после этого WS_EX_TOPMOST выставляется.
                    SetWindowPos(hwnd, new IntPtr(-2) /* HWND_NOTOPMOST */, 0, 0, 0, 0, flags);
                    SetWindowPos(hwnd, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, flags);
                    if (!IsTopmostHwnd()) App.Log("FULLSCREEN TOPMOST failed");
                }
            }
            else if (IsTopmostHwnd())
            {
                SetWindowPos(hwnd, new IntPtr(-2) /* HWND_NOTOPMOST */, 0, 0, 0, 0, flags);
            }
        }
        catch (Exception ex)
        {
            App.Log("FULLSCREEN ZORDER: " + ex.Message);
        }
    }

    /// <summary>
    /// Сообщает оболочке Windows, что окно полноэкранное (ITaskbarList2::MarkFullscreenWindow).
    /// Без этой разметки панель задач может оставаться поверх полноэкранного видео.
    /// </summary>
    /// <summary>
    /// Принудительно растягивает окно на весь монитор в физических пикселях.
    /// Разворачивание WPF иногда оставляет окно в рабочей области (панель задач сверху),
    /// особенно если оно уже было maximized до входа в полноэкранное видео.
    /// </summary>
    private void ForceFullscreenBounds()
    {
        if (QaOffscreen) return;
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            var monitor = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(monitor, ref info)) return;
            var width = info.rcMonitor.Right - info.rcMonitor.Left;
            var height = info.rcMonitor.Bottom - info.rcMonitor.Top;
            if (width <= 0 || height <= 0) return;
            const uint flags = 0x0004 /* SWP_NOZORDER */ | 0x0010 /* SWP_NOACTIVATE */;
            SetWindowPos(hwnd, IntPtr.Zero, info.rcMonitor.Left, info.rcMonitor.Top, width, height, flags);
        }
        catch (Exception ex)
        {
            App.Log("FULLSCREEN BOUNDS: " + ex.Message);
        }
    }

    private void ApplyTaskbarFullscreen(bool fullscreen)
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            if (fullscreen)
            {
                if (_taskbarList == null)
                {
                    var list = (ITaskbarList2)new TaskbarListCoClass();
                    list.HrInit();
                    _taskbarList = list;
                }
                _taskbarList.MarkFullscreenWindow(hwnd, true);
                _taskbarFullscreenMarked = true;
            }
            else if (_taskbarFullscreenMarked)
            {
                _taskbarList?.MarkFullscreenWindow(hwnd, false);
                _taskbarFullscreenMarked = false;
            }
        }
        catch (Exception ex)
        {
            App.Log("TASKBAR FULLSCREEN: " + ex.Message);
        }
    }

    /// <summary>
    /// Переводит окно в настоящий полноэкранный режим на время видео (и обратно):
    /// при входе окно разворачивается на весь монитор (WM_GETMINMAXINFO использует rcMonitor),
    /// помечается полноэкранным для панели задач и поднимается над ней; при выходе возвращается
    /// прежнее состояние окна.
    /// </summary>
    /// <summary>Сохраняет состояние окна, его обычные границы и фокус перед входом в полноэкранный режим.</summary>
    private void CaptureFullscreenRestoreState()
    {
        _preFullscreenState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
        _preFullscreenTopmost = Topmost;
        _preFullscreenBoundsValid = false;
        try
        {
            if (_preFullscreenState == WindowState.Normal)
            {
                _preFullscreenBounds = new Rect(Left, Top, Width, Height);
                _preFullscreenBoundsValid = true;
            }
            else
            {
                var rb = RestoreBounds;
                if (!rb.IsEmpty && rb.Width > 0 && rb.Height > 0 &&
                    !double.IsInfinity(rb.Width) && !double.IsInfinity(rb.Height))
                {
                    _preFullscreenBounds = rb;
                    _preFullscreenBoundsValid = true;
                }
            }
        }
        catch { }
        try
        {
            _preFullscreenFocus = Keyboard.FocusedElement is IInputElement el
                ? new WeakReference<IInputElement>(el)
                : null;
        }
        catch { _preFullscreenFocus = null; }
    }

    private void RestorePreFullscreenFocus()
    {
        var target = _preFullscreenFocus;
        _preFullscreenFocus = null;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_isContentFullscreen) return;
            try
            {
                if (target != null && target.TryGetTarget(out var el) &&
                    el is UIElement u && u.IsVisible && u.IsEnabled)
                {
                    u.Focus();
                    if (ReferenceEquals(u, AddressBox)) AddressBox.SelectAll();
                    return;
                }
            }
            catch { }
            FocusActiveContent();
        }), DispatcherPriority.Input);
    }

    /// <summary>
    /// Повторно применяет полноэкранные границы после системных событий (смена монитора/DPI,
    /// перезапуск проводника, перестановка z-order). Пока окно не активно (Alt+Tab, другой
    /// диалог), Topmost и полноэкранная разметка панели задач не навязываются обратно.
    /// </summary>
    private void ReassertFullscreenWindow()
    {
        if (!_isContentFullscreen || _fsReasserting) return;
        _fsReasserting = true;
        try
        {
            // Полноэкранный режим всегда идёт в WindowState.Normal: под развёрнутым (WS_MAXIMIZE)
            // окном Windows 11 удерживает панель задач поверх даже при Topmost и MarkFullscreenWindow.
            if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
            ForceFullscreenBounds();
            if (IsActive)
            {
                ApplyFullscreenZOrder(true);
                ApplyTaskbarFullscreen(true);
            }
        }
        catch (Exception ex)
        {
            App.Log("FULLSCREEN REASSERT: " + ex.Message);
        }
        finally { _fsReasserting = false; }
    }

    private void ApplyContentFullscreenWindow(bool entering)
    {
        if (QaOffscreen)
        {
            // Изолированные автотесты не должны перекрывать экран пользователя и менять
            // геометрию окна: проверяем ту же логику z-order/панели задач без захвата монитора.
            if (entering)
            {
                CaptureFullscreenRestoreState();
                _windowFullscreen = true;
                App.Log($"FULLSCREEN enter qa=1 state={_preFullscreenState}");
                ApplyFullscreenZOrder(true);
                ApplyTaskbarFullscreen(true);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_isContentFullscreen) { ApplyFullscreenZOrder(true); ApplyTaskbarFullscreen(true); }
                }), DispatcherPriority.ApplicationIdle);
            }
            else
            {
                _windowFullscreen = false;
                ApplyFullscreenZOrder(_preFullscreenTopmost);
                ApplyTaskbarFullscreen(false);
                UpdateWindowStateUi();
                App.Log($"FULLSCREEN exit qa=1 restore={_preFullscreenState} bounds={(int)Left},{(int)Top},{(int)Width}x{(int)Height}");
                RestorePreFullscreenFocus();
            }
            return;
        }
        try
        {
            if (entering)
            {
                CaptureFullscreenRestoreState();
                _windowFullscreen = true;
                // Windows 11 оставляет панель задач поверх развёрнутого (WS_MAXIMIZE) окна, даже если
                // оно растянуто на весь монитор, помечено Topmost и MarkFullscreenWindow. Поэтому на
                // время полноэкранного режима переводим окно в Normal (в т.ч. из Maximized/Minimized)
                // и вручную занимаем им весь монитор.
                if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
                ForceFullscreenBounds();
                // Поднимаем окно над панелью задач и помечаем его полноэкранным для оболочки Windows.
                ApplyFullscreenZOrder(true);
                ApplyTaskbarFullscreen(true);
                App.Log($"FULLSCREEN enter state={_preFullscreenState} bounds={(int)Left},{(int)Top},{(int)Width}x{(int)Height}");
                // WPF/оболочка могут применить смену состояния и z-order асинхронно — подтверждаем после обработки диспетчера.
                Dispatcher.BeginInvoke(new Action(ReassertFullscreenWindow), DispatcherPriority.ApplicationIdle);
            }
            else
            {
                _windowFullscreen = false;
                ApplyTaskbarFullscreen(false);
                ApplyFullscreenZOrder(_preFullscreenTopmost);
                // Возвращаем сохранённое состояние. Чтобы после разворачивания сохранились и прежние
                // обычные границы (RestoreBounds), для Maximized сначала задаём их в состоянии Normal.
                if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
                if (_preFullscreenBoundsValid)
                {
                    Left = _preFullscreenBounds.Left;
                    Top = _preFullscreenBounds.Top;
                    Width = _preFullscreenBounds.Width;
                    Height = _preFullscreenBounds.Height;
                }
                if (_preFullscreenState == WindowState.Maximized)
                {
                    WindowState = WindowState.Maximized;
                }
                else
                {
                    WindowState = WindowState.Normal;
                }
                App.Log($"FULLSCREEN exit restore={_preFullscreenState} bounds={(int)Left},{(int)Top},{(int)Width}x{(int)Height} windowState={WindowState}");
                RestorePreFullscreenFocus();
            }
            UpdateWindowStateUi();
        }
        catch (Exception ex)
        {
            App.Log("WINDOW FULLSCREEN: " + ex.Message);
        }
    }

    private void FocusTabContentSoon(BrowserTab tab)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (tab.IsClosed || !tab.CoreReady || !ReferenceEquals(tab, _activeTab)) return;
            if (_windowMinimized) return;
            if (AddressBox.IsKeyboardFocusWithin || FindBox.IsKeyboardFocusWithin) return;
            try { tab.View.Focus(); } catch { }
        }), DispatcherPriority.ApplicationIdle);
    }

    private void FocusActiveContent()
    {
        if (_activeTab == null || !_activeTab.CoreReady) return;
        try { _activeTab.View.Focus(); } catch { }
    }

    private void CloseTab(BrowserTab tab, bool closeTreeBranch = true)
    {
        if (tab.IsClosed) return;
        if (closeTreeBranch && _settings.TabTree)
        {
            // Закрытие ветки: вместе с родительской вкладкой закрываются все её дочерние.
            var descendants = TreeDescendants(tab);
            foreach (var d in descendants)
                if (!d.IsClosed) CloseTab(d, closeTreeBranch: false);
        }
        CancelTabPreview(tab);
        ResetReadAloudOnTabEvent(tab);
        if (ReferenceEquals(tab, _siteInfoTab)) HideSiteInfoPopup();
        if (ReferenceEquals(tab, _qrTab)) HideQrPopup();
        if (ReferenceEquals(tab, _activeTab)) CloseOmnibox();
        RememberClosedTab(tab);
        ClearGmMenusForTab(tab);
        ClearPendingVaultOffer(tab);
        _gmOpenedTabIds.Remove(tab.Id);
        _recoveryAttempts.Remove(tab.Id);
        _recoveryWindowStart.Remove(tab.Id);
        _tabPreviewTokens.Remove(tab.Id);
        tab.IsPlayingAudio = false;
        BrowserTab? splitPartner = null;
        if (IsSplitActive && (ReferenceEquals(tab, _splitLeft) || ReferenceEquals(tab, _splitRight)))
        {
            splitPartner = ReferenceEquals(tab, _splitLeft) ? _splitRight : _splitLeft;
            ExitSplitScreen();
        }
        tab.IsClosed = true;
        OnTabClosingFeatures(tab);

        var index = _tabs.IndexOf(tab);
        var wasActive = ReferenceEquals(tab, _activeTab);
        if (wasActive) _activeTab = null;
        if (index >= 0) _tabs.RemoveAt(index);
        foreach (var orphan in _tabs)
            if (orphan.ParentTabId == tab.Id) orphan.ParentTabId = null;

        DetachTabVisual(tab);
        OnTabClosedForGroups(tab);
        try
        {
            if (tab.View != null) DisposeTabView(tab.View);
        }
        catch (Exception ex)
        {
            App.Log("CLOSE TAB DISPOSE: " + ex.Message);
        }

        if (_tabs.Count == 0)
        {
            HideLinkPreview();
            UpdateWindowTitle();
            // При переключении рабочего пространства новую вкладку откроет само переключение.
            if (!_isClosing && _initialized && _env != null && !_switchingWorkspace)
                _ = CreateTabAsync(NewTabUrl(), activate: true);
            return;
        }

        if (wasActive)
        {
            BrowserTab? next = (splitPartner != null && !splitPartner.IsClosed && _tabs.Contains(splitPartner) && !IsHiddenFeatureServiceTab(splitPartner))
                ? splitPartner
                : null;
            if (next == null)
            {
                // Скрытую служебную вкладку Радара не показываем пользователю при закрытии активной.
                var candidates = _tabs.Where(t => !t.IsClosed && !IsHiddenFeatureServiceTab(t)).ToList();
                if (candidates.Count > 0) next = candidates[Math.Clamp(index, 0, candidates.Count - 1)];
            }
            if (next != null) SetActiveTab(next, true);
            else if (!_isClosing && _initialized && _env != null && !_switchingWorkspace)
                _ = CreateTabAsync(NewTabUrl(), activate: true);
            else
                UpdateWindowTitle();
        }
        else
        {
            UpdateTabsUi();
            PersistSession();
        }
    }

    private void CycleTab(int delta)
    {
        if (_activeTab == null) return;
        // Служебные скрытые вкладки (проверка Радара) в переключении Ctrl+Tab не участвуют.
        var visible = _tabs.Where(t => !t.IsClosed && !IsHiddenFeatureServiceTab(t)).ToList();
        if (visible.Count < 2) return;
        var idx = visible.IndexOf(_activeTab);
        if (idx < 0) { SetActiveTab(visible[0], true); return; }
        var next = visible[((idx + delta) % visible.Count + visible.Count) % visible.Count];
        SetActiveTab(next, true);
    }

    private void PersistSession()
    {
        if (!_initialized || _switchingWorkspace) return;
        try
        {
            var snapshot = SnapshotOpenTabs();
            if (snapshot == null) return;
            SettingsStore.SaveSession(snapshot);
            if (_workspacesReady) PersistActiveWorkspace(snapshot);
        }
        catch (Exception ex)
        {
            App.Log("PERSIST SESSION: " + ex.Message);
        }
    }

    // ───────────────────────────── события WebView2 ─────────────────────────────

    private void OnWebResourceRequested(BrowserTab tab, CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (tab.IsClosed) return;
        try
        {
            var uriText = e.Request.Uri;
            if (!Uri.TryCreate(uriText, UriKind.Absolute, out var uri)) return;
            if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            {
                // Страховка «только HTTPS» на сетевом уровне: если http-документ всё же успел
                // дойти до сетевого слоя (например, при навигации через CDP), возвращаем 307
                // на https до отправки запроса — открытый http-запрос не уходит с машины.
                if (uri.Scheme == Uri.UriSchemeHttp && e.ResourceContext == CoreWebView2WebResourceContext.Document &&
                    _settings.HttpsOnly && TryBuildHttpsOnlyUpgrade(uriText, out var httpsNetUrl))
                {
                    try
                    {
                        App.Log("HTTPS-ONLY net-redirect " + uriText + " -> " + httpsNetUrl);
                        e.Response = core.Environment.CreateWebResourceResponse(
                            new MemoryStream(Array.Empty<byte>()), 307, "Temporary Redirect",
                            "Location: " + httpsNetUrl + "\r\nCache-Control: no-store");
                        return;
                    }
                    catch (Exception ex)
                    {
                        App.Log("HTTPS-ONLY NET: " + ex.Message);
                    }
                }
                // Сигналы конфиденциальности (Firefox / Helium): Global Privacy Control и Do Not Track.
                if (_settings.PrivacySignals)
                {
                    try
                    {
                        e.Request.Headers.SetHeader("Sec-GPC", "1");
                        e.Request.Headers.SetHeader("DNT", "1");
                    }
                    catch (Exception ex)
                    {
                        if (!_privacyHeaderErrorLogged)
                        {
                            _privacyHeaderErrorLogged = true;
                            App.Log("PRIVACY HEADERS: " + ex.Message);
                        }
                    }
                }
            }
            if (!AdblockEngine.ShouldBlock(uri, e.ResourceContext)) return;

            tab.BlockedCount++;
            _blockedTotal++;
            if (AdblockEngine.IsYouTubeAdBreak(uri))
            {
                // Пустой JSON 200 для mid-roll запроса: реклама не приходит, плеер не уходит в ошибку.
                e.Response = core.Environment.CreateWebResourceResponse(
                    new MemoryStream(AdblockEngine.EmptyJsonResponse, writable: false), 200, "OK",
                    "Content-Type: application/json; charset=utf-8\r\nCache-Control: no-store");
            }
            else
            {
                e.Response = core.Environment.CreateWebResourceResponse(
                    new MemoryStream(Array.Empty<byte>()), 403, "Blocked by ASTRA Protect",
                    "Content-Type: text/plain; charset=utf-8");
            }
            UpdateShieldUi();
            if (tab.IsNewTab) _ = ApplyNewTabStateAsync(tab);
        }
        catch (Exception ex)
        {
            App.Log("ADBLOCK: " + ex.Message);
        }
    }

    private void OnNavigationStarting(BrowserTab tab, CoreWebView2NavigationStartingEventArgs e)
    {
        if (tab.IsClosed) return;
        // Firefox-подобный режим «только HTTPS»: http-переходы на внешние хосты поднимаются до https.
        // Сначала отменяем исходный переход, и только потом логируем/показываем уведомление.
        if (TryGetHttpsOnlyUpgrade(e.Uri, out var httpsOnlyUrl))
        {
            e.Cancel = true;
            CompleteHttpsOnlyUpgrade(tab, e.Uri, httpsOnlyUrl);
            return;
        }
        ClearGmMenusForTab(tab);
        if (TabContextPopup.IsOpen) TabContextPopup.IsOpen = false;
        tab.IsLoading = true;
        if (!IsWebErrorPageUrl(e.Uri))
        {
            tab.Url = e.Uri;
            tab.IsNewTab = IsNewTabUrl(e.Uri);
            tab.IsInternal = AddressResolver.IsInternalUri(e.Uri);
        }
        ApplyTabMute(tab);
        tab.DetectedLang = "";
        tab.TranslateLang = "";
        tab.TranslateBusy = false;
        CancelTranslate(tab);
        tab.ReaderAvailable = false;
        tab.ReaderActive = false;
        tab.BlockedCount = 0;
        ResetReadAloudOnTabEvent(tab);
        if (tab.SiteThemeColor != null)
        {
            tab.SiteThemeColor = null;
            if (ReferenceEquals(tab, _activeTab)) SyncActiveSiteTint();
        }
        if (ReferenceEquals(tab, _siteInfoTab)) HideSiteInfoPopup();
        if (ReferenceEquals(tab, _qrTab)) HideQrPopup();
        if (tab.IsNewTab)
        {
            tab.Title = "Новая вкладка";
            tab.FaviconImage.Source = null;
            UpdateTabVisual(tab);
        }
        else if (tab.IsInternal)
        {
            tab.Title = InternalTitle(e.Uri);
            tab.FaviconImage.Source = null;
            UpdateTabVisual(tab);
        }
        if (ReferenceEquals(tab, _activeTab))
        {
            HideLinkPreview();
            if (VideoSpeedPopup != null && VideoSpeedPopup.IsOpen) VideoSpeedPopup.IsOpen = false;
            if (GesturesPopup != null && GesturesPopup.IsOpen) GesturesPopup.IsOpen = false;
            CloseOmnibox();
            HideReadAloudPopup();
            CloseFindPopup(false);
            if (!_addressEditing) UpdateAddressFromTab();
            UpdateNavButtons();
            UpdateTranslateUi();
            UpdateBookmarkUi();
            ApplyBookmarksBarVisibility(false);
            UpdateReadingUi();
            StartLoadingIndicator();
        }
    }

    private void OnSourceChanged(BrowserTab tab, CoreWebView2SourceChangedEventArgs e)
    {
        if (tab.IsClosed) return;
        try
        {
            var src = tab.Core.Source;
            if (!string.IsNullOrEmpty(src) && !src.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase) && !IsWebErrorPageUrl(src))
            {
                tab.Url = src;
                tab.IsNewTab = IsNewTabUrl(src);
                tab.IsInternal = AddressResolver.IsInternalUri(src);
                ApplyTabMute(tab);
            }
        }
        catch { }
        if (ReferenceEquals(tab, _activeTab))
        {
            if (!_addressEditing) UpdateAddressFromTab();
            ApplyBookmarksBarVisibility(false);
            UpdateReadingUi();
        }
    }

    private void OnNavigationCompleted(BrowserTab tab, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (tab.IsClosed) return;
        tab.IsLoading = false;
        try
        {
            var src = tab.Core.Source;
            if (!string.IsNullOrEmpty(src) && !src.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase) && !IsWebErrorPageUrl(src))
            {
                tab.Url = src;
                tab.IsNewTab = IsNewTabUrl(src);
                tab.IsInternal = AddressResolver.IsInternalUri(src);
            }
        }
        catch { }
        ApplyTabMute(tab);
        if (ReferenceEquals(tab, _activeTab)) SyncActiveSiteTint();

        if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
            App.Log($"NAV COMPLETE FAIL tab={tab.Id} status={e.WebErrorStatus}");

        if (tab.IsNewTab)
        {
            tab.Title = "Новая вкладка";
            tab.FaviconImage.Source = null;
            _ = ApplyNewTabStateAsync(tab);
        }
        else if (tab.IsInternal)
        {
            tab.Title = InternalTitle(tab.Url);
            tab.FaviconImage.Source = null;
            _ = PushInternalStateAsync(tab);
        }
        else
        {
            UpdateTitleFromCore(tab);
            _ = TryLoadFaviconAsync(tab);
            _ = DetectPageAsync(tab);
            if (!tab.IsPrivate && !IsEphemeralFeatureTab(tab) && e.IsSuccess && (tab.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || tab.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                HistoryStore.Add(tab.Url, tab.Title);
        }
        UpdateTabVisual(tab);

        if (ReferenceEquals(tab, _activeTab))
        {
            if (!_addressEditing) UpdateAddressFromTab();
            StopLoadingIndicator();
            UpdateNavButtons();
            UpdateWindowTitle();
            UpdateTranslateUi();
            UpdateBookmarkUi();
            ApplyBookmarksBarVisibility(false);
            UpdateReadingUi();
            UpdateLockUi();
            FocusTabContentSoon(tab);
        }
        ApplyStoredZoomForTab(tab);
        ApplyStoredVideoSpeed(tab);
        PushGestureSettings(tab);
        _ = ApplyReaderConfigAsync(tab);
        UpdateReadAloudUi();
        HandleVaultNavigationCompleted(tab, e.IsSuccess);
        _ = ApplyForceDarkAfterNavigationAsync(tab);
        _ = ApplyNightModeAfterNavigationAsync(tab);
        try { OnNavigationCompletedFeatures(tab, e.IsSuccess); } catch (Exception ex) { App.Log("FEATURES NAV: " + ex.Message); }
        PersistSession();
    }

    private void OnDocumentTitleChanged(BrowserTab tab)
    {
        if (tab.IsClosed) return;
        if (tab.IsNewTab) tab.Title = "Новая вкладка";
        else if (tab.IsInternal) tab.Title = InternalTitle(tab.Url);
        else
        {
            UpdateTitleFromCore(tab);
            if (!tab.IsPrivate && !IsEphemeralFeatureTab(tab) && !string.IsNullOrWhiteSpace(tab.Url)) HistoryStore.UpdateTitle(tab.Url, tab.Title);
        }
        UpdateTabVisual(tab);
        if (ReferenceEquals(tab, _activeTab)) UpdateWindowTitle();
    }

    private void UpdateTitleFromCore(BrowserTab tab)
    {
        try
        {
            var t = tab.Core.DocumentTitle;
            if (!string.IsNullOrWhiteSpace(t)) tab.Title = t.Trim();
            else if (Uri.TryCreate(tab.Url, UriKind.Absolute, out var u)) tab.Title = u.Host;
        }
        catch { }
    }

    private void OnHistoryChanged(BrowserTab tab)
    {
        if (tab.IsClosed) return;
        if (ReferenceEquals(tab, _activeTab)) UpdateNavButtons();
        _ = RefreshUrlFromPageAsync(tab);
        try { OnHistoryChangedFeatures(tab); } catch { }
    }

    private async Task RefreshUrlFromPageAsync(BrowserTab tab)
    {
        if (tab.IsClosed || !tab.CoreReady || !ReferenceEquals(tab, _activeTab) || _addressEditing) return;
        try
        {
            var json = await tab.Core.ExecuteScriptAsync("location.href");
            if (tab.IsClosed || _addressEditing || !ReferenceEquals(tab, _activeTab)) return;
            var href = JsonSerializer.Deserialize<string>(json);
            if (!string.IsNullOrEmpty(href) && !href.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase) && !IsWebErrorPageUrl(href))
            {
                tab.Url = href;
                tab.IsNewTab = IsNewTabUrl(href);
                tab.IsInternal = AddressResolver.IsInternalUri(href);
                if (!_addressEditing) UpdateAddressFromTab();
                UpdateNavButtons();
                PersistSession();
            }
        }
        catch { }
    }

    private async Task TryLoadFaviconAsync(BrowserTab tab)
    {
        if (tab.IsClosed || !tab.CoreReady || tab.IsNewTab || tab.IsInternal) return;
        try
        {
            using var stream = await tab.Core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            if (stream == null || tab.IsClosed || tab.IsNewTab || tab.IsInternal) return;
            byte[] bytes;
            using (var ms = new MemoryStream())
            {
                // Поток иконки WebView2 не поддерживает Position — читаем его с начала как есть.
                await stream.CopyToAsync(ms);
                bytes = ms.ToArray();
            }
            if (bytes.Length == 0) return;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            tab.FaviconImage.Source = bmp;
            tab.FaviconImage.Visibility = Visibility.Visible;
            tab.FaviconGlyph.Visibility = Visibility.Collapsed;
            // Родная иконка сайта — в кэш закладок; приватные и служебные вкладки ничего не сохраняют.
            if (!tab.IsPrivate && !IsEphemeralFeatureTab(tab))
            {
                var bookmarked = BookmarksStore.ContainsHost(tab.Url);
                if (FaviconService.StoreNative(tab.Url, bytes, bookmarked) && bookmarked)
                {
                    if (Dispatcher.CheckAccess()) UpdateBookmarksBarItems();
                    else _ = Dispatcher.BeginInvoke(new Action(UpdateBookmarksBarItems));
                }
            }
        }
        catch
        {
            // оставляем буквенный монохромный значок
        }
    }

    private async Task DetectPageAsync(BrowserTab tab)
    {
        if (tab.IsClosed || !tab.CoreReady || tab.IsNewTab || tab.IsInternal) return;
        if (!(tab.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || tab.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))) return;
        try
        {
            var json = await tab.Core.ExecuteScriptAsync("window.__astraDetectLang ? window.__astraDetectLang() : null");
            if (tab.IsClosed || string.IsNullOrWhiteSpace(json)) return;
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
            var lang = doc.RootElement.TryGetProperty("lang", out var l) && l.ValueKind == JsonValueKind.String ? (l.GetString() ?? "") : "";
            var reader = doc.RootElement.TryGetProperty("reader", out var r) && r.ValueKind == JsonValueKind.True;
            tab.DetectedLang = lang;
            tab.ReaderAvailable = reader;
            if (!string.IsNullOrEmpty(lang) && lang != "ru") TranslationService.WarmUp();
            if (ReferenceEquals(tab, _activeTab)) UpdateTranslateUi();
        }
        catch { /* страница могла не поддерживать скрипты */ }
    }

    private void OnNewWindowRequested(BrowserTab tab, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (tab.IsClosed) return;
        try
        {
            var uriText = e.Uri ?? "";
            if (!e.IsUserInitiated) return;
            if (string.IsNullOrWhiteSpace(uriText) || uriText.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase)) return;
            if (!Uri.TryCreate(uriText, UriKind.Absolute, out var uri)) return;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            {
                ShowPageToast(tab, "Внешняя ссылка заблокирована");
                return;
            }
            if (AdblockEngine.ShouldBlock(uri, CoreWebView2WebResourceContext.Other))
            {
                _blockedTotal++;
                UpdateShieldUi();
                return;
            }
            if (!AllowNewWindowRate(tab.Id))
            {
                App.Log("NEW WINDOW RATE LIMITED tab=" + tab.Id);
                return;
            }
            // Новая вкладка наследует приватность исходной: ссылка из приватной вкладки
            // не должна открываться в обычном профиле с сохранённой сессией.
            // OpenTabFrom запоминает источник для «Созвездий».
            OpenTabFrom(tab, uri.AbsoluteUri, tab.IsPrivate);
        }
        catch (Exception ex)
        {
            App.Log("NEW WINDOW: " + ex.Message);
        }
    }

    /// <summary>
    /// Сообщения newtab/hub/internal принимаются только от собственных страниц ASTRA (виртуальный хост
    /// astra.newtab). Внешние сайты тоже умеют вызывать chrome.webview.postMessage, поэтому проверка
    /// источника обязательна: иначе страница могла бы менять настройки или вызывать действия хаба.
    /// </summary>
    private static bool IsTrustedInternalSource(BrowserTab tab, string? source)
    {
        if (tab.IsClosed) return false;
        var s = (source ?? "").Trim();
        if (s.Length > 0)
        {
            if (!Uri.TryCreate(s, UriKind.Absolute, out var u)) return false;
            return u.Scheme == Uri.UriSchemeHttps &&
                   string.Equals(u.Host, "astra.newtab", StringComparison.OrdinalIgnoreCase);
        }
        // На некоторых сборках WebView2 Source может быть пустым — тогда опираемся на состояние вкладки.
        return tab.IsNewTab || tab.IsInternal;
    }

    private void OnWebMessageReceived(BrowserTab tab, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (tab.IsClosed) return;
        try
        {
            var json = e.WebMessageAsJson;
            if (string.IsNullOrWhiteSpace(json)) return;
            using var doc = JsonDocument.Parse(json);
            // Clone отвязывает элемент от JsonDocument: асинхронные обработчики читают его после возврата из метода.
            var root = doc.RootElement.Clone();
            if (root.ValueKind != JsonValueKind.Object) return;

            // Мост пользовательских скриптов: сообщения { rb: "gm", ... }.
            if (root.TryGetProperty("rb", out var rbEl) && rbEl.ValueKind == JsonValueKind.String && rbEl.GetString() == "gm")
            {
                HandleGmMessage(tab, root, e.Source, script => { _ = ExecuteScriptSafe(tab, script); });
                return;
            }

            // Новые функции: { rb: "feat", ... } принимаются только от обычной веб-страницы
            // этого же origin (не от newtab/internal и не от встроенных фреймов).
            if (root.TryGetProperty("rb", out var featRb) && featRb.ValueKind == JsonValueKind.String && featRb.GetString() == "feat")
            {
                if (_featuresReady && !tab.IsNewTab && !tab.IsInternal && IsWebUrl(tab.Url) && IsSamePageOrigin(tab, e.Source))
                    HandleFeatureWebMessage(tab, root);
                return;
            }

            if (!root.TryGetProperty("type", out var typeEl) || typeEl.ValueKind != JsonValueKind.String) return;
            var type = typeEl.GetString();
            if (type != null && type.StartsWith("vault", StringComparison.Ordinal))
            {
                HandleVaultMessage(tab, type, root, e.Source);
                return;
            }

            var trustedInternal = IsTrustedInternalSource(tab, e.Source);

            switch (type)
            {
                case "navigate":
                    if (!trustedInternal) break;
                    if (root.TryGetProperty("url", out var urlEl) && urlEl.ValueKind == JsonValueKind.String)
                    {
                        var raw = urlEl.GetString() ?? "";
                        var resolved = AddressResolver.ResolveExternal(raw, NewTabUrl());
                        if (resolved != null) NavigateTab(tab, resolved);
                    }
                    break;

                case "settings":
                    if (!trustedInternal) break;
                    HandleSettingsMessage(root, tab);
                    break;

                case "openDefaultApps":
                    if (!trustedInternal) break;
                    DefaultBrowserService.OpenDefaultAppsSettings();
                    break;

                case "resetSettings":
                    if (!trustedInternal) break;
                    HandleResetSettingsMessage(root);
                    break;

                case "readerPrefs":
                    if (tab.ReaderActive && IsSamePageOrigin(tab, e.Source))
                        HandleReaderPrefsMessage(root, tab);
                    break;

                case "shortcut":
                    HandleShortcutWebMessage(tab, root, e.Source);
                    break;

                case "themeColor":
                    HandleSiteThemeColorMessage(tab, root, e.Source);
                    break;

                case "internalReady":
                    if (!trustedInternal || !tab.IsInternal) break;
                    _ = PushInternalStateAsync(tab);
                    OnInternalReady(tab);
                    break;

                case "internalAction":
                    if (!trustedInternal || !tab.IsInternal) break;
                    HandleInternalAction(tab, root);
                    break;

                case "translateRequest":
                    HandleTranslateRequest(tab, root);
                    break;

                case "translateState":
                    HandleTranslateState(tab, root);
                    break;

                case "readerState":
                    tab.ReaderActive = root.TryGetProperty("active", out var ra) && ra.ValueKind == JsonValueKind.True;
                    if (ReferenceEquals(tab, _activeTab)) UpdateTranslateUi();
                    break;

                case "pipState":
                    HandlePipState(tab, root);
                    break;

                case "linkPreview":
                    HandleLinkPreview(tab, root);
                    break;

                case "mouseGesture":
                    HandleMouseGesture(tab, root);
                    break;

                case "readAloudState":
                    HandleReadAloudState(tab, root);
                    break;

                case "regionShot":
                    HandleRegionShotMessage(tab, root);
                    break;
            }
        }
        catch (Exception ex)
        {
            App.Log("WEB MESSAGE: " + ex.Message);
        }
    }

    private void HandleSettingsMessage(JsonElement root, BrowserTab? source = null)
    {
        try { HandleFeatureSettingsMessage(root); } catch (Exception ex) { App.Log("FEATURES SETTINGS: " + ex.Message); }
        var changed = false;
        var oldVertical = _settings.VerticalTabs;
        var oldTabPosition = _settings.TabPosition;
        var oldDensity = _settings.Density;
        var oldHidden = string.Join(",", _settings.HiddenToolbarButtons ?? new List<string>());
        var oldNight = _settings.NightMode;
        var oldForceDark = _settings.ForceDarkPages;
        var oldBookmarksMode = _settings.BookmarksBarMode;
        var oldTabPreviews = _settings.TabPreviews;
        var oldSiteThemeColor = _settings.SiteThemeColor;
        var oldTabTree = _settings.TabTree;
        var oldCookieBanner = _settings.CookieBannerHiding;
        var oldBlockPings = _settings.BlockPings;
        var oldNetLimit = _settings.NetworkLimitKbps;
        var oldBatterySaver = _settings.BatterySaver;
        var oldMemory = _settings.MemoryLimitMb;
        var oldAutoSleep = _settings.AutoSleepMinutes;
        var oldSidebar = SidebarSignature();
        var oldReader = ReaderSignature();
        var oldEngine = _settings.Engine;
        var oldCustomEngines = JsonSerializer.Serialize(_settings.CustomSearchEngines);
        var oldAppIcon = _settings.AppIcon;
        var oldShortcuts = JsonSerializer.Serialize(_settings.Shortcuts);
        if (root.TryGetProperty("theme", out var th) && th.ValueKind == JsonValueKind.String)
        {
            var v = th.GetString();
            if (v is "dark" or "light" or "amoled" && _settings.Theme != v) { _settings.Theme = v; changed = true; }
        }
        if (root.TryGetProperty("accent", out var ac) && ac.ValueKind == JsonValueKind.String)
        {
            var v = ac.GetString() ?? "";
            if (HexColorRegex.IsMatch(v))
            {
                v = v.ToLowerInvariant();
                if (_settings.Accent != v) { _settings.Accent = v; changed = true; }
            }
        }
        if (root.TryGetProperty("anim", out var an) && (an.ValueKind == JsonValueKind.True || an.ValueKind == JsonValueKind.False))
        {
            var v = an.GetBoolean();
            if (_settings.Anim != v) { _settings.Anim = v; _settings.NewTabAnimations = v; changed = true; }
        }
        if (root.TryGetProperty("density", out var den) && den.ValueKind == JsonValueKind.String)
        {
            var v = den.GetString();
            if (v is "compact" or "normal" or "spacious" && _settings.Density != v) { _settings.Density = v; changed = true; }
        }
        if (root.TryGetProperty("hiddenToolbarButtons", out var hb) && hb.ValueKind == JsonValueKind.Array)
        {
            var next = ParseStringArray(root, "hiddenToolbarButtons");
            var cur = _settings.HiddenToolbarButtons ?? new List<string>();
            if (!next.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).SequenceEqual(cur.OrderBy(x => x, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase))
            {
                _settings.HiddenToolbarButtons = next;
                changed = true;
            }
        }
        var hasTabPositionProp = root.TryGetProperty("tabPosition", out var tpEl) && tpEl.ValueKind == JsonValueKind.String;
        if (root.TryGetProperty("verticalTabs", out var vt) && (vt.ValueKind == JsonValueKind.True || vt.ValueKind == JsonValueKind.False))
        {
            var v = vt.GetBoolean();
            var target = v ? "left" : "top";
            if (!hasTabPositionProp && _settings.TabPosition != target) { _settings.TabPosition = target; _settings.VerticalTabs = v; changed = true; }
        }
        if (hasTabPositionProp)
        {
            var v = tpEl.GetString();
            if (v is "top" or "left" or "right" && _settings.TabPosition != v)
            {
                _settings.TabPosition = v;
                _settings.VerticalTabs = v != "top";
                changed = true;
            }
        }
        if (root.TryGetProperty("engine", out var en) && en.ValueKind == JsonValueKind.String)
        {
            var v = (en.GetString() ?? "").Trim().ToLowerInvariant();
            if (v.Length > 0 && v.Length <= 32 && _settings.Engine != v) { _settings.Engine = v; changed = true; }
        }
        if (root.TryGetProperty("customSearchEngines", out var cse) && cse.ValueKind == JsonValueKind.Array)
        {
            var next = ParseSearchEngines(root, "customSearchEngines");
            if (JsonSerializer.Serialize(next) != JsonSerializer.Serialize(_settings.CustomSearchEngines))
            {
                _settings.CustomSearchEngines = next;
                changed = true;
            }
        }
        // Снег и переключатели новой вкладки хранятся в единых настройках (и дублируются в localStorage для мгновенного старта).
        bool ReadToggle(string name, bool current, out bool value)
        {
            value = current;
            if (!root.TryGetProperty(name, out var el) || (el.ValueKind != JsonValueKind.True && el.ValueKind != JsonValueKind.False)) return false;
            value = el.GetBoolean();
            return value != current;
        }
        if (ReadToggle("newTabClock", _settings.NewTabClock, out var nbClock)) { _settings.NewTabClock = nbClock; changed = true; }
        if (ReadToggle("newTabDate", _settings.NewTabDate, out var nbDate)) { _settings.NewTabDate = nbDate; changed = true; }
        if (ReadToggle("newTabSearch", _settings.NewTabSearch, out var nbSearch)) { _settings.NewTabSearch = nbSearch; changed = true; }
        if (ReadToggle("newTabTiles", _settings.NewTabTiles, out var nbTiles)) { _settings.NewTabTiles = nbTiles; changed = true; }
        if (ReadToggle("newTabEye", _settings.NewTabEye, out var nbEye)) { _settings.NewTabEye = nbEye; changed = true; }
        if (root.TryGetProperty("newTabEyeMode", out var nbm) && nbm.ValueKind == JsonValueKind.String)
        {
            var v = SettingsStore.NormalizeEyeMode(nbm.GetString());
            if (_settings.NewTabEyeMode != v) { _settings.NewTabEyeMode = v; changed = true; }
        }
        if (root.TryGetProperty("newTabEyeSize", out var nbs) && nbs.ValueKind == JsonValueKind.Number && nbs.TryGetInt32(out var eyeSize))
        {
            eyeSize = SettingsStore.NormalizeEyeSize(eyeSize);
            if (_settings.NewTabEyeSize != eyeSize) { _settings.NewTabEyeSize = eyeSize; changed = true; }
        }
        if (root.TryGetProperty("newTabEyeGlyphSet", out var nbg) && nbg.ValueKind == JsonValueKind.String)
        {
            var v = SettingsStore.NormalizeEyeGlyphSet(nbg.GetString());
            if (_settings.NewTabEyeGlyphSet != v) { _settings.NewTabEyeGlyphSet = v; changed = true; }
        }
        if (root.TryGetProperty("newTabEyeFps", out var nbf) && nbf.ValueKind == JsonValueKind.Number && nbf.TryGetInt32(out var eyeFps))
        {
            eyeFps = SettingsStore.NormalizeEyeFps(eyeFps);
            if (_settings.NewTabEyeFps != eyeFps) { _settings.NewTabEyeFps = eyeFps; changed = true; }
        }
        if (root.TryGetProperty("appIcon", out var aic) && aic.ValueKind == JsonValueKind.String)
        {
            var v = SettingsStore.NormalizeAppIcon(aic.GetString());
            if (_settings.AppIcon != v) { _settings.AppIcon = v; changed = true; }
        }
        if (root.TryGetProperty("snow", out var sn0) && (sn0.ValueKind == JsonValueKind.True || sn0.ValueKind == JsonValueKind.False))
        {
            var v = sn0.GetBoolean();
            if (_settings.NewTabSnow != v) { _settings.NewTabSnow = v; changed = true; }
        }
        if (ReadToggle("newTabSnow", _settings.NewTabSnow, out var nbSnow)) { _settings.NewTabSnow = nbSnow; changed = true; }
        if (ReadToggle("snowFlakes", _settings.SnowFlakes, out var nbFlakes)) { _settings.SnowFlakes = nbFlakes; changed = true; }
        if (ReadToggle("snowDrifts", _settings.SnowDrifts, out var nbDrifts)) { _settings.SnowDrifts = nbDrifts; changed = true; }
        if (ReadToggle("snowDriftSearch", _settings.SnowDriftSearch, out var nbDriftSearch)) { _settings.SnowDriftSearch = nbDriftSearch; changed = true; }
        if (ReadToggle("snowDriftTiles", _settings.SnowDriftTiles, out var nbDriftTiles)) { _settings.SnowDriftTiles = nbDriftTiles; changed = true; }
        if (ReadToggle("snowDriftAddress", _settings.SnowDriftAddress, out var nbDriftAddress)) { _settings.SnowDriftAddress = nbDriftAddress; changed = true; }
        if (ReadToggle("snowDriftBottom", _settings.SnowDriftBottom, out var nbDriftBottom)) { _settings.SnowDriftBottom = nbDriftBottom; changed = true; }
        if (ReadToggle("snowErase", _settings.SnowErase, out var nbErase)) { _settings.SnowErase = nbErase; changed = true; }
        if (root.TryGetProperty("snowDensity", out var sd) && sd.ValueKind == JsonValueKind.String)
        {
            var v = sd.GetString();
            if (v is "low" or "normal" or "high" && _settings.SnowDensity != v) { _settings.SnowDensity = v; changed = true; }
        }
        if (root.TryGetProperty("memoryLimitMb", out var ml) && ml.ValueKind == JsonValueKind.Number && ml.TryGetInt32(out var memMb))
        {
            memMb = Math.Clamp(memMb, 0, 131072);
            if (_settings.MemoryLimitMb != memMb) { _settings.MemoryLimitMb = memMb; changed = true; }
        }
        if (root.TryGetProperty("sidebarOpen", out var so) && (so.ValueKind == JsonValueKind.True || so.ValueKind == JsonValueKind.False))
        {
            var v = so.GetBoolean();
            if (_settings.SidebarOpen != v) { _settings.SidebarOpen = v; changed = true; }
        }
        if (root.TryGetProperty("sidebarMode", out var sm) && sm.ValueKind == JsonValueKind.String)
        {
            var v = sm.GetString();
            if (v is "bookmarks" or "history" or "reading" && _settings.SidebarMode != v) { _settings.SidebarMode = v; changed = true; }
        }
        if (root.TryGetProperty("sidebarSide", out var ss) && ss.ValueKind == JsonValueKind.String)
        {
            var v = ss.GetString();
            if (v is "left" or "right" && _settings.SidebarSide != v) { _settings.SidebarSide = v; changed = true; }
        }
        if (root.TryGetProperty("sidebarWidth", out var sw) && sw.ValueKind == JsonValueKind.Number && sw.TryGetDouble(out var swVal))
        {
            swVal = double.IsFinite(swVal) ? Math.Clamp(Math.Round(swVal), 220, 560) : 320;
            if (Math.Abs(_settings.SidebarWidth - swVal) > 0.5) { _settings.SidebarWidth = swVal; changed = true; }
        }
        if (root.TryGetProperty("readerTheme", out var rt) && rt.ValueKind == JsonValueKind.String)
        {
            var v = rt.GetString();
            if (v is "auto" or "light" or "dark" && _settings.ReaderTheme != v) { _settings.ReaderTheme = v; changed = true; }
        }
        if (root.TryGetProperty("readerFontSize", out var rfs) && rfs.ValueKind == JsonValueKind.Number && rfs.TryGetDouble(out var rfsVal))
        {
            rfsVal = double.IsFinite(rfsVal) ? Math.Clamp(Math.Round(rfsVal, 1), 14, 26) : 17;
            if (Math.Abs(_settings.ReaderFontSize - rfsVal) > 0.05) { _settings.ReaderFontSize = rfsVal; changed = true; }
        }
        if (root.TryGetProperty("readerWidth", out var rw) && rw.ValueKind == JsonValueKind.Number && rw.TryGetInt32(out var rwVal))
        {
            rwVal = Math.Clamp(rwVal, 520, 1100);
            if (_settings.ReaderWidth != rwVal) { _settings.ReaderWidth = rwVal; changed = true; }
        }
        if (root.TryGetProperty("passwordAutofill", out var pa) && (pa.ValueKind == JsonValueKind.True || pa.ValueKind == JsonValueKind.False))
        {
            var v = pa.GetBoolean();
            if (_settings.PasswordAutofill != v) { _settings.PasswordAutofill = v; changed = true; }
        }
        if (root.TryGetProperty("passwordSavePrompt", out var ps) && (ps.ValueKind == JsonValueKind.True || ps.ValueKind == JsonValueKind.False))
        {
            var v = ps.GetBoolean();
            if (_settings.PasswordSavePrompt != v) { _settings.PasswordSavePrompt = v; changed = true; }
        }
        var userscriptsChanged = false;
        if (root.TryGetProperty("userscriptsEnabled", out var ue) && (ue.ValueKind == JsonValueKind.True || ue.ValueKind == JsonValueKind.False))
        {
            var v = ue.GetBoolean();
            if (_settings.UserscriptsEnabled != v)
            {
                _settings.UserscriptsEnabled = v;
                userscriptsChanged = true;
                changed = true;
                if (!v) _gmMenus.Clear();
            }
        }
        if (root.TryGetProperty("userscriptCookies", out var uc) && (uc.ValueKind == JsonValueKind.True || uc.ValueKind == JsonValueKind.False))
        {
            var v = uc.GetBoolean();
            if (_settings.UserscriptCookies != v) { _settings.UserscriptCookies = v; changed = true; }
        }
        if (root.TryGetProperty("nightMode", out var nm) && (nm.ValueKind == JsonValueKind.True || nm.ValueKind == JsonValueKind.False))
        {
            var v = nm.GetBoolean();
            if (_settings.NightMode != v) { _settings.NightMode = v; changed = true; }
        }
        if (root.TryGetProperty("forceDark", out var fd) && (fd.ValueKind == JsonValueKind.True || fd.ValueKind == JsonValueKind.False))
        {
            var v = fd.GetBoolean();
            if (_settings.ForceDarkPages != v) { _settings.ForceDarkPages = v; changed = true; }
        }
        if (root.TryGetProperty("autoSleepMinutes", out var sl) && sl.ValueKind == JsonValueKind.Number && sl.TryGetInt32(out var sleepMin))
        {
            sleepMin = Math.Clamp(sleepMin, 0, 720);
            if (_settings.AutoSleepMinutes != sleepMin) { _settings.AutoSleepMinutes = sleepMin; changed = true; }
        }
        if (root.TryGetProperty("bookmarksBarMode", out var bm) && bm.ValueKind == JsonValueKind.String)
        {
            var v = bm.GetString();
            if (v is "newtab" or "always" or "never" && _settings.BookmarksBarMode != v) { _settings.BookmarksBarMode = v; changed = true; }
        }
        if (root.TryGetProperty("tabPreviews", out var tp) && (tp.ValueKind == JsonValueKind.True || tp.ValueKind == JsonValueKind.False))
        {
            var v = tp.GetBoolean();
            if (_settings.TabPreviews != v) { _settings.TabPreviews = v; changed = true; }
        }
        if (root.TryGetProperty("siteThemeColor", out var stc) && (stc.ValueKind == JsonValueKind.True || stc.ValueKind == JsonValueKind.False))
        {
            var v = stc.GetBoolean();
            if (_settings.SiteThemeColor != v) { _settings.SiteThemeColor = v; changed = true; }
        }
        if (root.TryGetProperty("tabTree", out var tt) && (tt.ValueKind == JsonValueKind.True || tt.ValueKind == JsonValueKind.False))
        {
            var v = tt.GetBoolean();
            if (_settings.TabTree != v) { _settings.TabTree = v; changed = true; }
        }
        if (root.TryGetProperty("httpsOnly", out var ho) && (ho.ValueKind == JsonValueKind.True || ho.ValueKind == JsonValueKind.False))
        {
            var v = ho.GetBoolean();
            if (_settings.HttpsOnly != v) { _settings.HttpsOnly = v; changed = true; }
        }
        if (root.TryGetProperty("privacySignals", out var pv) && (pv.ValueKind == JsonValueKind.True || pv.ValueKind == JsonValueKind.False))
        {
            var v = pv.GetBoolean();
            if (_settings.PrivacySignals != v) { _settings.PrivacySignals = v; changed = true; }
        }
        if (root.TryGetProperty("cookieBanner", out var cb) && (cb.ValueKind == JsonValueKind.True || cb.ValueKind == JsonValueKind.False))
        {
            var v = cb.GetBoolean();
            if (_settings.CookieBannerHiding != v) { _settings.CookieBannerHiding = v; changed = true; }
        }
        if (root.TryGetProperty("blockPings", out var bp) && (bp.ValueKind == JsonValueKind.True || bp.ValueKind == JsonValueKind.False))
        {
            var v = bp.GetBoolean();
            if (_settings.BlockPings != v) { _settings.BlockPings = v; changed = true; }
        }
        if (root.TryGetProperty("networkLimitKbps", out var nl) && nl.ValueKind == JsonValueKind.Number && nl.TryGetInt32(out var netVal))
        {
            netVal = Math.Clamp(netVal, 0, 102400);
            if (_settings.NetworkLimitKbps != netVal) { _settings.NetworkLimitKbps = netVal; changed = true; }
        }
        if (root.TryGetProperty("batterySaver", out var bs) && (bs.ValueKind == JsonValueKind.True || bs.ValueKind == JsonValueKind.False))
        {
            var v = bs.GetBoolean();
            if (_settings.BatterySaver != v) { _settings.BatterySaver = v; changed = true; }
        }
        if (root.TryGetProperty("clearOnExit", out var ce) && (ce.ValueKind == JsonValueKind.True || ce.ValueKind == JsonValueKind.False))
        {
            var v = ce.GetBoolean();
            if (_settings.ClearOnExit != v) { _settings.ClearOnExit = v; changed = true; }
        }
        if (root.TryGetProperty("clearOnExitSiteData", out var ces) && (ces.ValueKind == JsonValueKind.True || ces.ValueKind == JsonValueKind.False))
        {
            var v = ces.GetBoolean();
            if (_settings.ClearOnExitSiteData != v) { _settings.ClearOnExitSiteData = v; changed = true; }
        }
        if (root.TryGetProperty("clearOnExitCache", out var cec) && (cec.ValueKind == JsonValueKind.True || cec.ValueKind == JsonValueKind.False))
        {
            var v = cec.GetBoolean();
            if (_settings.ClearOnExitCache != v) { _settings.ClearOnExitCache = v; changed = true; }
        }
        if (root.TryGetProperty("clearOnExitHistory", out var ceh) && (ceh.ValueKind == JsonValueKind.True || ceh.ValueKind == JsonValueKind.False))
        {
            var v = ceh.GetBoolean();
            if (_settings.ClearOnExitHistory != v) { _settings.ClearOnExitHistory = v; changed = true; }
        }
        if (root.TryGetProperty("shortcuts", out var sc) && sc.ValueKind == JsonValueKind.Object)
        {
            var next = ShortcutCatalog.ParseOverrides(sc);
            if (JsonSerializer.Serialize(next) != JsonSerializer.Serialize(_settings.Shortcuts))
            {
                _settings.Shortcuts = next;
                changed = true;
            }
        }
        if (!changed) return;

        // Единая валидация: поисковые системы, скрытые кнопки, положение вкладок, снег и т. д.
        SettingsStore.Sanitize(_settings);
        SettingsStore.Save(_settings);

        if (!_settings.TabPreviews || _settings.TabPreviews != oldTabPreviews) HideTabPreview();
        if (userscriptsChanged) _ = RefreshExtensionInjectionsAsync();
        if (_settings.Density != oldDensity) ApplyDensity();
        if (_settings.AppIcon != oldAppIcon) ApplyAppIcon();
        if (string.Join(",", _settings.HiddenToolbarButtons ?? new List<string>()) != oldHidden) ApplyToolbarVisibility();
        if (_settings.TabPosition != oldTabPosition || _settings.VerticalTabs != oldVertical) ApplyVerticalTabs(false);
        if (_settings.BookmarksBarMode != oldBookmarksMode) ApplyBookmarksBarVisibility(false);
        if (_settings.MemoryLimitMb != oldMemory || _settings.AutoSleepMinutes != oldAutoSleep) UpdateGxUi();
        if (oldSidebar != SidebarSignature()) ApplySidebar(false);
        if (oldReader != ReaderSignature()) _ = PushReaderConfigToAllTabsAsync();
        if (_settings.ForceDarkPages != oldForceDark)
        {
            foreach (var tab in _tabs.ToList())
                _ = ApplyForceDarkAfterNavigationAsync(tab);
        }
        if (_settings.NightMode != oldNight)
        {
            foreach (var tab in _tabs.ToList())
                _ = ApplyNightModeAfterNavigationAsync(tab);
        }
        ApplyPrivacySideEffects(oldCookieBanner, oldBlockPings, oldNetLimit, oldBatterySaver);
        if (_settings.SiteThemeColor != oldSiteThemeColor) SyncActiveSiteTint();
        if (_settings.TabTree != oldTabTree) RefreshTabStripOrder();
        if (JsonSerializer.Serialize(_settings.Shortcuts) != oldShortcuts) PushShortcutsToAllTabs();
        ApplyChromeTheme();
        if (_settings.Engine != oldEngine || JsonSerializer.Serialize(_settings.CustomSearchEngines) != oldCustomEngines)
            App.Log("SEARCH ENGINE set=" + _settings.Engine + " custom=" + _settings.CustomSearchEngines.Count);
        BroadcastSettingsToNewTabs();
        RefreshSnowChrome();
    }

    private void HandleShortcut(string action)
    {
        switch (action)
        {
            case "newtab":
                _ = CreateTabAsync(NewTabUrl(), activate: true);
                break;
            case "privatenewtab":
                _ = CreateTabAsync(AddressResolver.BuildNewTabUrl(_settings, false, isPrivate: true), activate: true, isPrivate: true);
                break;
            case "closetab":
                if (_activeTab != null) CloseTab(_activeTab);
                break;
            case "focusaddr":
                FocusAddressBar();
                break;
            case "nexttab":
                CycleTab(1);
                break;
            case "prevtab":
                CycleTab(-1);
                break;
            case "history":
                _ = CreateTabAsync(InternalUrl("history"), activate: true);
                break;
            case "downloads":
                _ = CreateTabAsync(InternalUrl("downloads"), activate: true);
                break;
            case "bookmark":
                ToggleBookmarkForActiveTab();
                break;
            case "togglebookmarks":
                CycleBookmarksBarMode();
                break;
            case "verticaltabs":
                ToggleVerticalTabs();
                break;
            case "readlater":
                ToggleReadLaterForActiveTab();
                break;
            case "splitview":
                ToggleSplitScreen();
                break;
            case "myflow":
                ToggleNotesPanel();
                break;
            case "cleardata":
                _ = CreateTabAsync(InternalUrl("clear"), activate: true);
                break;
            case "print":
                PrintActivePage();
                break;
            case "hardreload":
                _ = HardReloadActiveTabAsync();
                break;
            case "fullscreen":
                ToggleFullscreenMode();
                break;
            case "savepage":
                _ = SavePageMhtmlAsync();
                break;
            case "screenshot":
                _ = CapturePageScreenshotAsync();
                break;
            case "find":
                OpenFindPopup();
                break;
            case "reopentab":
                ReopenClosedTab();
                break;
            case "tabsearch":
                OpenTabSearch();
                break;
            case "quickcommands":
                OpenQuickCommands();
                break;
            case "regionshot":
                StartRegionScreenshot();
                break;
            case "zoomin":
                ZoomActive(1);
                break;
            case "zoomout":
                ZoomActive(-1);
                break;
            case "zoomreset":
                ZoomResetActive();
                break;
            case "pip":
                _ = TogglePipForActiveTabAsync();
                break;
            case "videospeed":
                OpenVideoSpeedPopup();
                break;
            case "workspaces":
                OpenWorkspacePopup();
                break;
            case "readaloud":
                OpenReadAloudPopup();
                break;
            case "mutesite":
                if (_activeTab != null && !_activeTab.IsClosed) ToggleSiteMuteForTab(_activeTab);
                break;
            case "togglesplit":
                ToggleSplitScreen();
                break;
            case "togglenotes":
                ToggleNotesPanel();
                break;
            case "sidebar":
                ToggleSidebar();
                break;
            case "reader":
                if (_activeTab != null && !_activeTab.IsClosed && _activeTab.ReaderAvailable)
                    _ = ExecuteScriptSafe(_activeTab, "window.__astraToggleReader && window.__astraToggleReader();");
                else if (_activeTab != null && !_activeTab.IsClosed)
                    ShowPageToast(_activeTab, "Режим чтения недоступен на этой странице");
                break;
        }
    }

    /// <summary>
    /// Рассылка настроек newtab-страницам с коалесценцией: серия быстрых изменений
    /// (ползунки, переключатели, сброс раздела) отправляет в каждую вкладку один
    /// актуальный __astraApplySettings вместо очереди промежуточных IPC-вызовов.
    /// </summary>
    private void BroadcastSettingsToNewTabs()
    {
        if (_settingsBroadcastQueued) return;
        _settingsBroadcastQueued = true;
        Dispatcher.BeginInvoke(new Action(FlushSettingsBroadcast), DispatcherPriority.Background);
    }

    private void FlushSettingsBroadcast()
    {
        _settingsBroadcastQueued = false;
        if (_isClosing) return;
        var script = $"window.__astraApplySettings && window.__astraApplySettings({SettingsJson()});";
        foreach (var tab in _tabs.ToList())
        {
            if (tab.IsClosed || !tab.CoreReady || !tab.IsNewTab) continue;
            _ = ExecuteScriptSafe(tab, script);
        }
    }

    private async Task PushNewTabTopAsync(BrowserTab tab)
    {
        if (tab.IsClosed || !tab.CoreReady || !tab.IsNewTab) return;
        try
        {
            var top = HistoryStore.TopSites(8);
            var favicons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var site in top)
            {
                if (string.IsNullOrWhiteSpace(site.Host)) continue;
                var fav = FaviconService.FaviconUrlForUrl(site.Url);
                if (!string.IsNullOrWhiteSpace(fav)) favicons[site.Host.ToLowerInvariant()] = fav;
            }
            var json = JsonSerializer.Serialize(new { sites = top, favicons }, CamelOpts);
            await ExecuteScriptSafe(tab, $"window.__astraPushTop && window.__astraPushTop({json});");
        }
        catch { }
    }

    private async Task RefreshNewTabTopAsync()
    {
        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || !t.CoreReady || !t.IsNewTab) continue;
            await PushNewTabTopAsync(t);
        }
    }

    private async Task ApplyNewTabStateAsync(BrowserTab tab)
    {
        if (tab.IsClosed || !tab.CoreReady || !tab.IsNewTab) return;
        await ExecuteScriptSafe(tab, $"window.__astraApplySettings && window.__astraApplySettings({SettingsJson()});");
        await PushFeatureFlagsAsync(tab);
        await ExecuteScriptSafe(tab, $"window.__astraProtect && window.__astraProtect({_blockedTotal});");
        await PushNewTabTopAsync(tab);
        if (tab.IsClosed || !tab.CoreReady) return;
        var paused = ShouldPauseNewTabParticles(tab);
        await ExecuteScriptSafe(tab, $"window.__astraPauseParticles && window.__astraPauseParticles({(paused ? "true" : "false")});");
    }

    private async Task ExecuteScriptSafe(BrowserTab tab, string script)
    {
        if (tab.IsClosed || !tab.CoreReady) return;
        try { await tab.Core.ExecuteScriptAsync(script); }
        catch (Exception ex)
        {
            if (!tab.IsClosed) App.Log("EXEC SCRIPT: " + ex.Message);
        }
    }

    private void PauseActiveLiving(bool paused)
    {
        if (_activeTab == null || _activeTab.IsClosed || !_activeTab.CoreReady || !_activeTab.IsNewTab) return;
        _ = ExecuteScriptSafe(_activeTab, $"window.__astraPauseParticles && window.__astraPauseParticles({(paused ? "true" : "false")});");
    }

    // ───────────────────────────── внутренние страницы ─────────────────────────────

    /// <summary>Пушит свежее состояние во все открытые внутренние страницы нужных разделов.</summary>
    private async Task SyncInternalViewsAsync(params string[] views)
    {
        var wanted = views != null && views.Length > 0 ? new HashSet<string>(views, StringComparer.OrdinalIgnoreCase) : null;
        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || !t.CoreReady || !t.IsInternal) continue;
            var view = AddressResolver.InternalViewOf(t.Url);
            if (wanted != null && !wanted.Contains(view)) continue;
            await PushInternalStateAsync(t);
        }
    }

    private async Task PushInternalStateAsync(BrowserTab tab)
    {
        if (tab.IsClosed || !tab.CoreReady || !tab.IsInternal) return;
        try
        {
            var view = AddressResolver.InternalViewOf(tab.Url);
            if (view is "extensions" or "passwords" or "import")
            {
                await PushHubStateAsync(tab);
                return;
            }
            object payload;
            if (tab.Url.Contains("view=downloads", StringComparison.OrdinalIgnoreCase))
                payload = new { view = "downloads", items = _downloads.Snapshot() };
            else if (tab.Url.Contains("view=bookmarks", StringComparison.OrdinalIgnoreCase))
                payload = new { view = "bookmarks", items = BookmarksStore.All() };
            else if (tab.Url.Contains("view=reading", StringComparison.OrdinalIgnoreCase))
                payload = new { view = "reading", items = ReadingListStore.All() };
            else if (tab.Url.Contains("view=clear", StringComparison.OrdinalIgnoreCase))
            {
                await PushClearStateAsync(tab);
                return;
            }
            else
                payload = new { view = "history", items = HistoryStore.Recent(300) };
            var json = JsonSerializer.Serialize(payload, CamelOpts);
            await ExecuteScriptSafe(tab, $"window.__astraInternal && window.__astraInternal({json});");
        }
        catch (Exception ex)
        {
            App.Log("INTERNAL STATE: " + ex.Message);
        }
    }

    private void HandleInternalAction(BrowserTab tab, JsonElement root)
    {
        if (!root.TryGetProperty("action", out var actEl) || actEl.ValueKind != JsonValueKind.String) return;
        var action = actEl.GetString() ?? "";
        if (IsHubAction(action))
        {
            HandleHubAction(tab, root.Clone(), action);
            return;
        }
        string Str(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "") : "";

        switch (action)
        {
            case "navigate":
                var url = AddressResolver.ResolveExternal(Str("url"), NewTabUrl());
                if (url != null)
                {
                    SetActiveTab(tab, true);
                    NavigateTab(tab, url);
                    FocusActiveContent();
                }
                break;
            case "clearHistory":
                HistoryStore.Clear();
                _ = SyncInternalViewsAsync("history", "clear");
                _ = RefreshNewTabTopAsync();
                break;
            case "clearDownloads":
                _downloads.ClearHistory();
                _ = SyncInternalViewsAsync("clear", "downloads");
                break;
            case "removeBookmark":
                BookmarksStore.Remove(Str("id"));
                UpdateBookmarkUi();
                UpdateBookmarksBarItems();
                _ = SyncInternalViewsAsync("bookmarks");
                break;
            case "reading":
                HandleReadingListAction(tab, Str("op"), Str("id"));
                break;
            case "clearData":
                _ = HandleClearDataGxAsync(tab, root);
                break;
            case "siteDataRefresh":
                _ = HandleSiteDataRefreshAsync(tab);
                break;
            case "clearSiteData":
                _ = HandleClearSiteDataAsync(tab, Str("site"));
                break;
            case "clearAllSiteData":
                _ = HandleClearAllSiteDataAsync(tab);
                break;
            case "download":
                var id = Str("id");
                switch (Str("op"))
                {
                    case "open": _downloads.Open(id, this); break;
                    case "show": _downloads.ShowInFolder(id); break;
                    case "pause": _downloads.Pause(id); break;
                    case "resume": _downloads.Resume(id); break;
                    case "cancel": _downloads.Cancel(id); break;
                    case "remove": _downloads.Remove(id); break;
                    case "retry": _downloads.Retry(id); break;
                    case "copyUrl": CopyDownloadUrl(id); break;
                    case "copyFile": CopyDownloadFile(id); break;
                    case "rename": HandleDownloadRenameAction(id, Str("name")); break;
                    case "openSource": OpenDownloadSourceById(id); break;
                    case "deleteFile": HandleDownloadDeleteFileAction(id); break;
                    case "drag": StartDownloadDragById(id); break;
                }
                // Действие пользователя (пауза/продолжить/отмена/удалить/повторить) отражаем
                // на странице «Загрузки» сразу, не дожидаясь debounce-таймера прогресса.
                if (Str("op") is "pause" or "resume" or "cancel" or "remove" or "retry" or "rename" or "deleteFile")
                    _ = SyncInternalViewsAsync("downloads");
                break;
        }
    }

    // ───────────────────────────── загрузки ─────────────────────────────

    private void OnDownloadsChanged()
    {
        try
        {
            UpdateDownloadsUi();
            if (DownloadsPopup.IsOpen) RenderDownloadsPopup();
            // Троттлинг, а не debounce: при непрерывном прогрессе страница «Загрузки»
            // всё равно получает обновления несколько раз в секунду.
            if (!_downloadsPushTimer.IsEnabled) _downloadsPushTimer.Start();
        }
        catch (Exception ex)
        {
            App.Log("DOWNLOADS UI: " + ex.Message);
        }
    }

    private void OnDownloadCompleted(DownloadItem item)
    {
        try { App.Log("DOWNLOAD FINISHED: " + item.FileName); } catch { }
        try { OnDownloadCompletedUi(item); }
        catch { /* уведомление не должно влиять на загрузку */ }
    }

    private List<DownloadItem> ActiveDownloads() => _downloads.Items.Where(x => x.State == "active" || x.State == "paused" || x.State == "queued").ToList();

    private void UpdateDownloadsUi()
    {
        var active = ActiveDownloads();
        if (active.Count == 0)
        {
            DownloadRing.Visibility = Visibility.Collapsed;
            DownloadsBtn.ToolTip = "Загрузки (Ctrl+J)";
            return;
        }
        var primary = active.FirstOrDefault(x => x.State == "active") ?? active[0];
        var paused = primary.State == "paused";
        var queued = primary.State == "queued";
        var label = paused ? "На паузе" : queued ? "В очереди" : "Загрузка";
        DownloadRing.Visibility = Visibility.Visible;
        const double totalUnits = 49.09; // длина окружности кольца (25px) в единицах толщины штриха
        if (primary.TotalBytes > 0)
        {
            var frac = Math.Clamp((double)primary.BytesReceived / primary.TotalBytes, 0.02, 1);
            DownloadRing.StrokeDashArray = new DoubleCollection { frac * totalUnits, totalUnits };
            var speed = !paused ? FormatSpeed(primary.SpeedBps) : "";
            DownloadsBtn.ToolTip = $"{label}: {primary.FileName} · {frac * 100:0}%" + (speed.Length > 0 ? " · " + speed : "");
        }
        else
        {
            DownloadRing.StrokeDashArray = new DoubleCollection { 8, totalUnits };
            var speed = !paused && !queued ? FormatSpeed(primary.SpeedBps) : "";
            DownloadsBtn.ToolTip = $"{label}: {primary.FileName}" + (speed.Length > 0 ? " · " + speed : "");
        }
        if (active.Count > 1) DownloadsBtn.ToolTip += $" (+ ещё {active.Count - 1})";
    }

    private static string FormatBytes(long n)
    {
        if (n < 0) return "";
        if (n < 1024) return n + " Б";
        string[] units = { "КБ", "МБ", "ГБ", "ТБ" };
        double v = n; var i = -1;
        do { v /= 1024; i++; } while (v >= 1024 && i < units.Length - 1);
        return v.ToString(v >= 100 ? "0" : v >= 10 ? "0.0" : "0.00").Replace('.', ',') + " " + units[i];
    }

    private static string FormatSpeed(double bytesPerSecond)
    {
        if (double.IsNaN(bytesPerSecond) || double.IsInfinity(bytesPerSecond) || bytesPerSecond < 1) return "";
        return FormatBytes((long)Math.Round(bytesPerSecond)) + "/с";
    }

    private static string FormatEta(double? seconds)
    {
        if (!seconds.HasValue || double.IsNaN(seconds.Value) || double.IsInfinity(seconds.Value) || seconds.Value <= 0) return "";
        var s = (long)Math.Ceiling(seconds.Value);
        if (s < 60) return s + " с";
        if (s < 3600) return $"{s / 60}:{s % 60:00}";
        return $"{s / 3600}:{(s % 3600) / 60:00}:{s % 60:00}";
    }

    private static string DownloadStateText(DownloadItem it)
    {
        switch (it.State)
        {
            case "active":
            {
                var parts = new List<string>();
                if (it.TotalBytes > 0)
                {
                    var pct = Math.Min(100, (int)Math.Round((double)it.BytesReceived / it.TotalBytes * 100));
                    parts.Add(pct + "%");
                    parts.Add(FormatBytes(it.BytesReceived) + " из " + FormatBytes(it.TotalBytes));
                }
                else
                {
                    parts.Add(FormatBytes(it.BytesReceived));
                }
                var speed = FormatSpeed(it.SpeedBps);
                if (speed.Length > 0)
                {
                    parts.Add(speed);
                    var eta = FormatEta(it.TotalBytes > it.BytesReceived ? (it.TotalBytes - it.BytesReceived) / it.SpeedBps : null);
                    if (eta.Length > 0) parts.Add("осталось " + eta);
                }
                if (it.Engine == "range" && it.Threads > 1) parts.Add("потоков: " + it.Threads);
                return string.Join(" · ", parts);
            }
            case "queued": return "в очереди";
            case "paused":
                if (it.TotalBytes > 0)
                {
                    var pct = Math.Min(100, (int)Math.Round((double)it.BytesReceived / it.TotalBytes * 100));
                    return $"пауза · {pct}% · {FormatBytes(it.BytesReceived)} из {FormatBytes(it.TotalBytes)}";
                }
                return "пауза";
            case "completed": return $"{FormatBytes(it.TotalBytes > 0 ? it.TotalBytes : it.BytesReceived)} · загружено";
            case "cancelled": return "отменено";
            case "interrupted":
                if (!string.IsNullOrWhiteSpace(it.Error)) return (it.CanResume ? "прервано · можно продолжить · " : "прервано · ") + it.Error;
                return it.CanResume ? "прервано · можно продолжить" : "прервано";
            default: return it.State;
        }
    }

    private Button MakeMiniIconButton(string pathData, string tip, Action onClick, bool danger = false)
    {
        var canvas = new Canvas { Width = 12, Height = 12 };
        var path = new Shapes.Path
        {
            Data = Geometry.Parse(pathData),
            StrokeThickness = 1.35,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        path.SetBinding(Shapes.Shape.StrokeProperty, new Binding("Foreground")
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1)
        });
        canvas.Children.Add(path);
        var btn = new Button
        {
            Style = (Style)FindResource("MiniIconButtonStyle"),
            Content = canvas,
            ToolTip = tip
        };
        btn.SetResourceReference(Control.ForegroundProperty, "MutedBrush");
        btn.Click += (_, e) => { e.Handled = true; onClick(); };
        return btn;
    }

    private sealed class DownloadRowRefs
    {
        public TextBlock Meta = null!;
        public Border? Prog;
        public Border? Fill;
    }

    private readonly Dictionary<string, DownloadRowRefs> _downloadRows = new();
    private string _downloadRowsSig = "";

    private void RenderDownloadsPopup()
    {
        var all = _downloads.Items.ToList();
        var active = all.Count(x => x.State == "active");
        var paused = all.Count(x => x.State == "paused");
        var queued = all.Count(x => x.State == "queued");
        var headParts = new List<string>();
        if (active > 0) headParts.Add($"активных: {active}");
        if (queued > 0) headParts.Add($"в очереди: {queued}");
        if (paused > 0) headParts.Add($"на паузе: {paused}");
        DownloadsHeaderCount.Text = headParts.Count > 0
            ? string.Join(" · ", headParts)
            : (all.Count > 0 ? $"последних: {Math.Min(all.Count, 6)}" : "");
        ClearDownloadsBtn.IsEnabled = _downloads.HasClearableHistory();

        if (all.Count == 0)
        {
            if (_downloadRowsSig.Length > 0 || DownloadsList.Children.Count == 0)
            {
                _downloadRowsSig = "";
                _downloadRows.Clear();
                DownloadsList.Children.Clear();
                DownloadsList.Children.Add(new TextBlock
                {
                    Text = "Пока нет загрузок",
                    FontSize = 12.5,
                    Foreground = (Brush)FindResource("MutedBrush"),
                    Margin = new Thickness(12, 14, 12, 16)
                });
            }
            return;
        }

        // Сначала живые (активные/в очереди/на паузе), затем свежая история.
        var ordered = all.Where(x => x.State is "active" or "queued" or "paused").Concat(all.Where(x => x.State is not ("active" or "queued" or "paused"))).ToList();
        var top = ordered.Take(6).ToList();
        // Полная перестройка — только когда меняется состав/состояния строк. Прогресс и
        // скорость обновляют уже созданные элементы, поэтому клики не «промахиваются»
        // и список не мигает во время активной загрузки.
        var sig = string.Join("|", top.Select(x => x.Id + ":" + x.State + ":" + (x.CanResume ? 1 : 0) + ":" + (x.TotalBytes > 0 ? 1 : 0) + ":" + x.FileName + ":" + x.Error));
        if (sig != _downloadRowsSig)
        {
            _downloadRowsSig = sig;
            _downloadRows.Clear();
            DownloadsList.Children.Clear();
            foreach (var it in top) BuildDownloadRow(it);
            return;
        }

        foreach (var it in top)
        {
            if (!_downloadRows.TryGetValue(it.Id, out var refs)) continue;
            refs.Meta.Text = DownloadStateText(it);
            UpdateDownloadRowProgress(refs, it);
        }
    }

    private void BuildDownloadRow(DownloadItem it)
    {
        var row = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(8, 7, 6, 7)
        };
        row.SetResourceReference(Border.BorderBrushProperty, "ChromeBorder");
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock
        {
            Text = it.FileName,
            FontSize = 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 262,
            HorizontalAlignment = HorizontalAlignment.Left,
            Cursor = it.State == "completed" ? Cursors.Hand : Cursors.Arrow
        };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        if (it.State == "completed")
        {
            name.ToolTip = "Открыть файл";
            var openId = it.Id;
            name.MouseLeftButtonUp += (_, e) => { e.Handled = true; _downloads.Open(openId, this); };
        }
        left.Children.Add(name);
        var meta = new TextBlock
        {
            Text = DownloadStateText(it),
            FontSize = 11,
            Margin = new Thickness(0, 1, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 262
        };
        meta.SetResourceReference(TextBlock.ForegroundProperty, it.State == "active" || it.State == "paused" || it.State == "queued" ? "AccentInkBrush" : "MutedBrush");
        left.Children.Add(meta);
        var refs = new DownloadRowRefs { Meta = meta };
        if (it.State == "active" || it.State == "paused" || it.State == "queued")
        {
            var prog = new Border { Height = 2, Width = 240, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 5, 0, 0), CornerRadius = new CornerRadius(1) };
            prog.SetResourceReference(Border.BackgroundProperty, "ChromeBorder");
            var fill = new Border { Height = 2, CornerRadius = new CornerRadius(1), HorizontalAlignment = HorizontalAlignment.Left };
            fill.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            prog.Child = fill;
            left.Children.Add(prog);
            refs.Prog = prog;
            refs.Fill = fill;
            UpdateDownloadRowProgress(refs, it);
        }
        _downloadRows[it.Id] = refs;
        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        if (it.State == "active" || it.State == "queued")
        {
            var id = it.Id;
            actions.Children.Add(MakeMiniIconButton("M3.4,2.4 V9.6 M8.6,2.4 V9.6", "Пауза", () => _downloads.Pause(id)));
            actions.Children.Add(MakeMiniIconButton("M2,2 L10,10 M10,2 L2,10", "Отменить загрузку", () => _downloads.Cancel(id), true));
        }
        else if (it.State == "paused" || (it.State == "interrupted" && it.CanResume))
        {
            var id = it.Id;
            var paused = it.State == "paused";
            actions.Children.Add(MakeMiniIconButton("M3.4,2.2 L10,6 L3.4,9.8 Z", "Продолжить", () => _downloads.Resume(id)));
            actions.Children.Add(MakeMiniIconButton("M2,2 L10,10 M10,2 L2,10", paused ? "Отменить загрузку" : "Убрать из списка", () => { if (paused) _downloads.Cancel(id); else _downloads.Remove(id); }, true));
        }
        else
        {
            if (it.State == "completed")
            {
                var id = it.Id;
                actions.Children.Add(MakeMiniIconButton("M1.5,3.8 H5 L6.2,5.1 H10.5 V10.2 H1.5 Z M1.5,3.8 V2 H4.8 L6,3.8", "Показать в папке", () => _downloads.ShowInFolder(id)));
            }
            var rid = it.Id;
            actions.Children.Add(MakeMiniIconButton("M2,2 L10,10 M10,2 L2,10", "Удалить из списка", () => _downloads.Remove(rid), true));
        }
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);

        row.Child = grid;
        AttachDownloadRowInteractions(row, it);
        DownloadsList.Children.Add(row);
    }

    private static void UpdateDownloadRowProgress(DownloadRowRefs refs, DownloadItem it)
    {
        if (refs.Fill == null) return;
        if (it.State == "queued")
            refs.Fill.Width = 24;
        else if (it.TotalBytes > 0)
            refs.Fill.Width = Math.Max(2, 240 * Math.Clamp((double)it.BytesReceived / it.TotalBytes, 0, 1));
        else
            refs.Fill.Width = 64;
        refs.Fill.Opacity = it.State == "paused" || it.State == "queued" ? .5 : 1;
    }

    private void DownloadsBtn_Click(object sender, RoutedEventArgs e)
    {
        if (ConsumeTriggerToggleClose(DownloadsPopup)) return;
        if (DownloadsPopup.IsOpen) { DownloadsPopup.IsOpen = false; return; }
        RenderDownloadsPopup();
        DownloadsPopup.HorizontalOffset = -(388 - 32) - 8;
        DownloadsPopup.IsOpen = true;
    }

    private void AllDownloadsBtn_Click(object sender, RoutedEventArgs e)
    {
        DownloadsPopup.IsOpen = false;
        _ = CreateTabAsync(InternalUrl("downloads"), activate: true);
    }

    private void ClearDownloadsBtn_Click(object sender, RoutedEventArgs e)
    {
        _downloads.ClearHistory();
        RenderDownloadsPopup();
    }

    // ───────────────────────────── перевод страницы ─────────────────────────────

    private static string HostOf(string? url)
    {
        try { return Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host.ToLowerInvariant() : ""; } catch { return ""; }
    }

    private static string LangName(string code) => code switch
    {
        "ru" => "Русский", "en" => "Английский", "uk" => "Украинский", "be" => "Белорусский", "de" => "Немецкий", "es" => "Испанский", _ => code
    };

    private bool CanTranslateActive()
    {
        var t = _activeTab;
        if (t == null || t.IsClosed || !t.CoreReady || t.IsNewTab || t.IsInternal) return false;
        if (!(t.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || t.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))) return false;
        if (string.IsNullOrEmpty(t.DetectedLang) || t.DetectedLang == "ru") return false;
        var host = HostOf(t.Url);
        if (host.Length > 0 && _settings.DoNotTranslateSites.Contains(host)) return false;
        return true;
    }

    private void UpdateTranslateUi()
    {
        var t = _activeTab;
        var can = CanTranslateActive();
        // Кнопки перевода и режима чтения теперь всегда на панели инструментов
        // (в духе Firefox): доступность отражается приглушённым цветом, активный режим — акцентом.
        if (TranslateBtn != null)
        {
            TranslateBtn.IsEnabled = can;
            if (can && t != null)
            {
                var active = !string.IsNullOrEmpty(t.TranslateLang);
                var busy = t.TranslateBusy;
                TranslateBtn.SetResourceReference(Control.ForegroundProperty, active || busy ? "AccentInkBrush" : "Text2Brush");
                TranslateBtn.ToolTip = busy ? "Перевод страницы…" : active ? "Перевод включён · изменить язык" : "Перевести страницу";
            }
            else if (!can)
            {
                TranslateBtn.SetResourceReference(Control.ForegroundProperty, "MutedBrush");
                TranslateBtn.ToolTip = t != null && !t.IsClosed && (t.IsNewTab || t.IsInternal || !t.CoreReady)
                    ? "Перевод страницы (откройте веб-страницу)"
                    : "Перевод страницы · язык не определён или сайт исключён";
            }
        }
        if (ReaderBtn != null)
        {
            var reader = t != null && !t.IsClosed && t.CoreReady && !t.IsNewTab && !t.IsInternal && t.ReaderAvailable;
            // Доступность определяет хост после разбора страницы; кнопка остаётся на панели,
            // но приглушается, пока режим чтения недоступен.
            ReaderBtn.IsEnabled = reader;
            if (reader && t != null)
            {
                ReaderBtn.SetResourceReference(Control.ForegroundProperty, t.ReaderActive ? "AccentInkBrush" : "Text2Brush");
                ReaderBtn.ToolTip = t.ReaderActive ? "Закрыть режим чтения" : "Режим чтения";
            }
            else
            {
                ReaderBtn.SetResourceReference(Control.ForegroundProperty, "MutedBrush");
                ReaderBtn.ToolTip = "Режим чтения (доступен на статьях)";
            }
        }
        UpdateToolbarButtons();
    }

    private void UpdateTranslatePopup()
    {
        var t = _activeTab;
        if (t == null) return;
        TranslateDetected.Text = "Язык страницы: " + (string.IsNullOrEmpty(t.DetectedLang) ? "не определён" : LangName(t.DetectedLang));
        var checks = new Dictionary<string, TextBlock>
        {
            ["ru"] = TCheckRu, ["en"] = TCheckEn, ["uk"] = TCheckUk, ["be"] = TCheckBe, ["de"] = TCheckDe, ["es"] = TCheckEs
        };
        foreach (var (code, block) in checks)
            block.Visibility = (!string.IsNullOrEmpty(t.TranslateLang) && t.TranslateLang == code) ? Visibility.Visible : Visibility.Collapsed;
        TranslateOriginalBtn.IsEnabled = !string.IsNullOrEmpty(t.TranslateLang) && !t.TranslateBusy;
        TranslateNeverBtn.IsEnabled = !t.TranslateBusy;
    }

    private void TranslateBtn_Click(object sender, RoutedEventArgs e)
    {
        if (ConsumeTriggerToggleClose(TranslatePopup)) return;
        if (TranslatePopup.IsOpen) { TranslatePopup.IsOpen = false; return; }
        if (!CanTranslateActive()) return;
        TranslationService.WarmUp();
        UpdateTranslatePopup();
        TranslatePopup.IsOpen = true;
    }

    private void TranslateLang_Click(object sender, RoutedEventArgs e)
    {
        TranslatePopup.IsOpen = false;
        var t = _activeTab;
        var lang = (sender as Button)?.Tag as string;
        if (t == null || string.IsNullOrEmpty(lang)) return;
        t.TranslateBusy = true;
        t.TranslateLang = "";
        if (ReferenceEquals(t, _activeTab)) UpdateTranslateUi();
        ShowPageToast(t, "Перевод страницы…");
        _ = ExecuteScriptSafe(t, $"window.__astraTranslate && window.__astraTranslate({JsonSerializer.Serialize(lang)});");
    }

    private static void CancelTranslate(BrowserTab tab)
    {
        var cts = tab.TranslateCts;
        tab.TranslateCts = null;
        if (cts == null) return;
        try { cts.Cancel(); } catch { }
        try { cts.Dispose(); } catch { }
    }

    private void TranslateOriginalBtn_Click(object sender, RoutedEventArgs e)
    {
        TranslatePopup.IsOpen = false;
        var t = _activeTab;
        if (t == null) return;
        _ = ExecuteScriptSafe(t, "window.__astraShowOriginal && window.__astraShowOriginal();");
    }

    private void TranslateNeverBtn_Click(object sender, RoutedEventArgs e)
    {
        TranslatePopup.IsOpen = false;
        var t = _activeTab;
        if (t == null) return;
        var host = HostOf(t.Url);
        if (host.Length > 0 && !_settings.DoNotTranslateSites.Contains(host))
        {
            _settings.DoNotTranslateSites.Add(host);
            SettingsStore.Save(_settings);
        }
        _ = ExecuteScriptSafe(t, "window.__astraShowOriginal && window.__astraShowOriginal();");
        t.TranslateLang = "";
        t.TranslateBusy = false;
        UpdateTranslateUi();
        ShowPageToast(t, "Перевод отключён для " + host);
    }

    private void HandleTranslateRequest(BrowserTab tab, JsonElement root)
    {
        if (!root.TryGetProperty("id", out var idEl) || !root.TryGetProperty("texts", out var textsEl) || textsEl.ValueKind != JsonValueKind.Array) return;
        var id = idEl.GetInt32();
        var lang = root.TryGetProperty("lang", out var langEl) && langEl.ValueKind == JsonValueKind.String ? (langEl.GetString() ?? "ru") : "ru";
        var texts = textsEl.EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
        if (texts.Length > 5000) texts = texts[..5000];

        // Новый запрос отменяет предыдущий перевод этой вкладки.
        CancelTranslate(tab);
        var cts = new CancellationTokenSource();
        tab.TranslateCts = cts;
        tab.TranslateBusy = true;
        tab.TranslateLang = "";
        if (ReferenceEquals(tab, _activeTab)) UpdateTranslateUi();
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await TranslationService.TranslateStreamingAsync(texts, lang,
                    async items =>
                    {
                        if (token.IsCancellationRequested) return;
                        var pairs = items.Select(x => new object?[] { x.index, x.text }).ToArray();
                        var chunkJson = JsonSerializer.Serialize(pairs);
                        // Дожидаемся выполнения скрипта в странице, чтобы пачки и финал шли по порядку.
                        var op = Dispatcher.InvokeAsync(() => ExecuteScriptSafe(tab,
                            $"window.__astraTranslateChunk && window.__astraTranslateChunk({id}, {chunkJson});"));
                        await op.Task.Unwrap().ConfigureAwait(false);
                    },
                    async (ok, error) =>
                    {
                        if (token.IsCancellationRequested) return;
                        var okJs = ok ? "true" : "false";
                        var errJson = JsonSerializer.Serialize(error ?? "");
                        var op = Dispatcher.InvokeAsync(() => ExecuteScriptSafe(tab,
                            $"window.__astraTranslateDone && window.__astraTranslateDone({id}, {okJs}, {errJson});"));
                        await op.Task.Unwrap().ConfigureAwait(false);
                    },
                    token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                try { App.Log("TRANSLATE TASK: " + ex.Message); } catch { }
            }
        });
    }

    private void HandleTranslateState(BrowserTab tab, JsonElement root)
    {
        var active = root.TryGetProperty("active", out var a) && a.ValueKind == JsonValueKind.True;
        var lang = root.TryGetProperty("lang", out var l) && l.ValueKind == JsonValueKind.String ? (l.GetString() ?? "") : "";
        var error = root.TryGetProperty("error", out var er) && er.ValueKind == JsonValueKind.String ? (er.GetString() ?? "") : "";
        if (!active) CancelTranslate(tab);
        tab.TranslateBusy = false;
        tab.TranslateLang = active ? lang : "";
        if (ReferenceEquals(tab, _activeTab))
        {
            UpdateTranslateUi();
            if (TranslatePopup.IsOpen) UpdateTranslatePopup();
        }
        if (!string.IsNullOrEmpty(error)) ShowPageToast(tab, error == "timeout" || error == "translate failed" ? "Не удалось перевести страницу" : "Перевод недоступен: " + error);
        else if (active) ShowPageToast(tab, "Страница переведена · " + LangName(lang));
    }

    private void ShowPageToast(BrowserTab tab, string text)
    {
        if (tab.IsClosed || !tab.CoreReady) return;
        _ = ExecuteScriptSafe(tab, $"window.__astraToast && window.__astraToast({JsonSerializer.Serialize(text)});");
    }

    private void ReaderBtn_Click(object sender, RoutedEventArgs e)
    {
        var t = _activeTab;
        if (t == null || !t.ReaderAvailable) return;
        _ = ExecuteScriptSafe(t, "window.__astraToggleReader && window.__astraToggleReader();");
    }

    // ───────────────────────────── поиск по странице ─────────────────────────────

    private void OpenFindPopup()
    {
        var t = _activeTab;
        if (t == null || t.IsClosed || !t.CoreReady) return;
        FindPopup.IsOpen = true;
        FindPopup.HorizontalOffset = Math.Max(8, ContentHost.ActualWidth - 404 - 8 - 12);
        FindBox.Focus();
        FindBox.SelectAll();
    }

    private void CloseFindPopup(bool clearSelection)
    {
        if (!FindPopup.IsOpen) return;
        FindPopup.IsOpen = false;
        FindBox.Text = "";
        FindCount.Text = "0/0";
        if (clearSelection && _activeTab != null && _activeTab.CoreReady)
            _ = ExecuteScriptSafe(_activeTab, "window.getSelection && window.getSelection().removeAllRanges();");
    }

    private void RunFind(int dir, bool fresh)
    {
        var t = _activeTab;
        if (t == null || t.IsClosed || !t.CoreReady) return;
        var q = FindBox.Text;
        if (string.IsNullOrEmpty(q))
        {
            FindCount.Text = "0/0";
            _ = ExecuteScriptSafe(t, "window.__astraFind && window.__astraFind('', 1, true);");
            return;
        }
        _ = RunFindAsync(t, q, dir, fresh);
    }

    private async Task RunFindAsync(BrowserTab tab, string q, int dir, bool fresh)
    {
        if (tab.IsClosed || !tab.CoreReady) return;
        try
        {
            var script = $"window.__astraFind ? window.__astraFind({JsonSerializer.Serialize(q)}, {dir}, {(fresh ? "true" : "false")}) : null";
            var json = await tab.Core.ExecuteScriptAsync(script);
            if (tab.IsClosed || !ReferenceEquals(tab, _activeTab) || FindBox.Text != q) return;
            using var doc = JsonDocument.Parse(json ?? "null");
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
            var count = doc.RootElement.TryGetProperty("count", out var c) ? c.GetInt32() : 0;
            var index = doc.RootElement.TryGetProperty("index", out var i) ? i.GetInt32() : 0;
            FindCount.Text = count > 0 ? $"{index}/{count}" : "0/0";
        }
        catch { }
    }

    private void FindBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!FindPopup.IsOpen) return;
        RunFind(1, true);
    }

    private void FindBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseFindPopup(true);
            FocusActiveContent();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            RunFind((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1, false);
            e.Handled = true;
        }
    }

    private void FindPrevBtn_Click(object sender, RoutedEventArgs e) => RunFind(-1, false);
    private void FindNextBtn_Click(object sender, RoutedEventArgs e) => RunFind(1, false);
    private void FindCloseBtn_Click(object sender, RoutedEventArgs e) { CloseFindPopup(true); FocusActiveContent(); }

    // ───────────────────────────── закладки и панель закладок ─────────────────────────────

    private void UpdateBookmarkUi()
    {
        var t = _activeTab;
        var can = t != null && !t.IsClosed && t.CoreReady && !t.IsNewTab && !t.IsInternal &&
                  (t.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || t.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
        StarBtn.Visibility = can ? Visibility.Visible : Visibility.Collapsed;
        if (!can || t == null) return;
        var marked = BookmarksStore.Contains(t.Url);
        StarPath.SetResourceReference(Shapes.Shape.StrokeProperty, marked ? "AccentInkBrush" : "MutedBrush");
        if (marked) StarPath.SetResourceReference(Shapes.Shape.FillProperty, "AccentBrush");
        else StarPath.Fill = Brushes.Transparent;
        StarBtn.ToolTip = marked ? "Убрать из закладок (Ctrl+D)" : "Добавить в закладки (Ctrl+D)";
    }

    private void ToggleBookmarkForActiveTab()
    {
        var t = _activeTab;
        if (t == null || t.IsClosed || t.IsNewTab || t.IsInternal ||
            !(t.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || t.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            if (t != null) ShowPageToast(t, "Эту страницу нельзя добавить в закладки");
            return;
        }
        var added = BookmarksStore.Toggle(t.Url, t.Title);
        if (added) _ = TryLoadFaviconAsync(t);
        UpdateBookmarkUi();
        UpdateBookmarksBarItems();
        RefreshBookmarksInternalPages();
        ShowPageToast(t, added ? "Закладка добавлена" : "Закладка удалена");
    }

    private void StarBtn_Click(object sender, RoutedEventArgs e) => ToggleBookmarkForActiveTab();

    // ───────────────────────────── панель закладок ─────────────────────────────

    private static string BookmarksBarModeLabel(string? mode) => mode switch
    {
        "always" => "всегда",
        "never" => "скрыта",
        _ => "на новой"
    };

    private bool BookmarksBarShouldShow()
    {
        if (_isContentFullscreen) return false;
        return _settings.BookmarksBarMode switch
        {
            "always" => true,
            "never" => false,
            _ => _activeTab != null && !_activeTab.IsClosed && _activeTab.IsNewTab
        };
    }

    private void ApplyBookmarksBarVisibility(bool save)
    {
        if (save) SettingsStore.Save(_settings);
        var mode = _settings.BookmarksBarMode is "always" or "never" ? _settings.BookmarksBarMode : "newtab";
        var show = BookmarksBarShouldShow();
        if (MenuBookmarksCheck != null)
            MenuBookmarksCheck.Visibility = mode == "never" ? Visibility.Collapsed : Visibility.Visible;
        if (MenuBookmarksHint != null)
            MenuBookmarksHint.Text = BookmarksBarModeLabel(mode);
        if (show == _bookmarksBarShownApplied && mode == _bookmarksBarModeApplied) return;
        _bookmarksBarShownApplied = show;
        _bookmarksBarModeApplied = mode;
        BookmarksBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        BookmarkRow.Height = new GridLength(show ? 34 : 0);
        if (!show && BookmarkContextPopup != null) BookmarkContextPopup.IsOpen = false;
        UpdateBookmarksBarItems();
    }

    private void SetBookmarksBarMode(string mode)
    {
        if (mode is not ("always" or "newtab" or "never")) mode = "newtab";
        _settings.BookmarksBarMode = mode;
        ApplyBookmarksBarVisibility(true);
        BroadcastSettingsToNewTabs();
    }

    private void CycleBookmarksBarMode()
    {
        var next = _settings.BookmarksBarMode switch
        {
            "newtab" => "always",
            "always" => "never",
            _ => "newtab"
        };
        _settings.BookmarksBarMode = next;
        ApplyBookmarksBarVisibility(true);
        BroadcastSettingsToNewTabs();
        var t = _activeTab;
        if (t != null && !t.IsClosed && t.CoreReady)
        {
            var text = next switch
            {
                "always" => "Панель закладок: всегда показывать",
                "never" => "Панель закладок скрыта",
                _ => "Панель закладок: только на новой вкладке"
            };
            ShowPageToast(t, text);
        }
    }

    private void UpdateBookmarksBarItems()
    {
        if (BookmarksPanel == null) return;
        BookmarksPanel.Children.Clear();
        var items = BookmarksStore.All();
        if (items.Count == 0)
        {
            var hint = new TextBlock
            {
                Text = "Панель закладок пуста — нажмите Ctrl+D, чтобы добавить страницу",
                FontSize = 11.5,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            BookmarksPanel.Children.Add(hint);
            return;
        }
        foreach (var b in items)
        {
            var titleText = string.IsNullOrWhiteSpace(b.Title) ? b.Url : b.Title;
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var iconHost = new Grid { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
            var glyph = new TextBlock
            {
                Text = BookmarkInitial(titleText),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            var image = new Image
            {
                Width = 16,
                Height = 16,
                Stretch = Stretch.Uniform,
                Visibility = Visibility.Collapsed,
                SnapsToDevicePixels = true
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            iconHost.Children.Add(glyph);
            iconHost.Children.Add(image);

            var title = new TextBlock
            {
                Text = titleText,
                FontSize = 12,
                Margin = new Thickness(6, 0, 0, 0),
                MaxWidth = 168,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            sp.Children.Add(iconHost);
            sp.Children.Add(title);

            var chip = new Border
            {
                Height = 28,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 0, 8, 0),
                Margin = new Thickness(0, 0, 2, 0),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = sp,
                ToolTip = titleText + "\n" + b.Url
            };

            var cached = FaviconService.TryGetCached(b.Url);
            if (cached != null)
            {
                image.Source = cached;
                image.Visibility = Visibility.Visible;
                glyph.Visibility = Visibility.Collapsed;
            }
            else if (!FaviconService.IsFailed(b.Url))
            {
                _ = LoadBookmarkFaviconAsync(b.Url, image, glyph);
            }

            chip.MouseEnter += (_, _) => chip.SetResourceReference(Border.BackgroundProperty, "HoverBrush");
            chip.MouseLeave += (_, _) => { chip.Background = Brushes.Transparent; chip.ClearValue(Border.BackgroundProperty); };
            chip.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (_activeTab != null) { NavigateTab(_activeTab, b.Url); FocusActiveContent(); }
            };
            chip.MouseDown += (_, e) =>
            {
                if (e.ChangedButton == MouseButton.Middle)
                {
                    e.Handled = true;
                    _ = CreateTabAsync(b.Url, activate: false);
                }
            };
            chip.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                OpenBookmarkContextMenu(b);
            };
            BookmarksPanel.Children.Add(chip);
        }
    }

    private static string BookmarkInitial(string? text)
    {
        var s = (text ?? "").Trim();
        if (s.Length == 0) return "•";
        try
        {
            var first = System.Globalization.StringInfo.GetNextTextElement(s);
            return first.ToUpperInvariant();
        }
        catch { return "•"; }
    }

    private async Task LoadBookmarkFaviconAsync(string url, Image image, TextBlock glyph)
    {
        var source = await FaviconService.GetAsync(url);
        if (source == null) return;
        void Apply()
        {
            try
            {
                image.Source = source;
                image.Visibility = Visibility.Visible;
                glyph.Visibility = Visibility.Collapsed;
            }
            catch { }
        }
        if (Dispatcher.CheckAccess()) Apply();
        else _ = Dispatcher.BeginInvoke(new Action(Apply));
    }

    private void BookmarksScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (BookmarksScroll.ScrollableWidth <= 0) return;
        BookmarksScroll.ScrollToHorizontalOffset(Math.Clamp(BookmarksScroll.HorizontalOffset - e.Delta, 0, BookmarksScroll.ScrollableWidth));
        e.Handled = true;
    }

    // ───────────────────────────── ресурсы и вкладки ─────────────────────────────

    private long GetAstraMemoryMb()
    {
        try
        {
            var myPid = (uint)Environment.ProcessId;
            var children = new Dictionary<uint, List<uint>>();
            var snap = CreateToolhelp32Snapshot(2 /* TH32CS_SNAPPROCESS */, 0);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return Environment.WorkingSet / 1048576;
            try
            {
                var pe = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
                if (Process32First(snap, ref pe))
                {
                    do
                    {
                        if (!children.TryGetValue(pe.th32ParentProcessID, out var list)) { list = new List<uint>(); children[pe.th32ParentProcessID] = list; }
                        list.Add(pe.th32ProcessID);
                    } while (Process32Next(snap, ref pe));
                }
            }
            finally { CloseHandle(snap); }

            long total = 0;
            var queue = new Queue<uint>();
            var seen = new HashSet<uint> { myPid };
            queue.Enqueue(myPid);
            while (queue.Count > 0)
            {
                var pid = queue.Dequeue();
                try
                {
                    using var p = System.Diagnostics.Process.GetProcessById((int)pid);
                    total += p.WorkingSet64;
                }
                catch { }
                if (!children.TryGetValue(pid, out var kids)) continue;
                foreach (var k in kids)
                    if (seen.Add(k)) queue.Enqueue(k);
            }
            return total / 1048576;
        }
        catch
        {
            return Environment.WorkingSet / 1048576;
        }
    }

    private void RefreshResources()
    {
        ResourceMemText.Text = $"Память ASTRA: {GetAstraMemoryMb()} МБ";
        var live = _tabs.Where(t => !t.IsClosed).ToList();
        ResourceSubText.Text = $"Вкладок: {live.Count} · фоновых: {live.Count(t => !ReferenceEquals(t, _activeTab))} · приостановлено: {live.Count(t => t.IsSuspended)}";
        ResourcesList.Children.Clear();
        foreach (var tab in live)
        {
            var isActive = ReferenceEquals(tab, _activeTab);
            var row = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(8, 6, 6, 6) };
            row.SetResourceReference(Border.BorderBrushProperty, "ChromeBorder");
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleText = (tab.IsPrivate ? "◐ " : (isActive ? "● " : "")) + tab.Title;
            var title = new TextBlock
            {
                Text = titleText,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = tab.Url
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, isActive ? "TextBrush" : "Text2Brush");
            Grid.SetColumn(title, 0);
            grid.Children.Add(title);

            var state = new TextBlock
            {
                Text = tab.IsSuspended ? "сон" : (isActive ? "активна" : "фон"),
                FontSize = 10.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 8, 0)
            };
            state.SetResourceReference(TextBlock.ForegroundProperty, tab.IsSuspended ? "AccentInkBrush" : "MutedBrush");
            Grid.SetColumn(state, 1);
            grid.Children.Add(state);

            if (!isActive)
            {
                var action = new TextBlock
                {
                    Text = tab.IsSuspended ? "Разбудить" : "Усыпить",
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center,
                    Cursor = Cursors.Hand,
                    Padding = new Thickness(4, 2, 4, 2)
                };
                action.SetResourceReference(TextBlock.ForegroundProperty, "AccentInkBrush");
                var captured = tab;
                action.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    if (captured.IsSuspended) ResumeTab(captured); else _ = SuspendTabAsync(captured);
                };
                Grid.SetColumn(action, 2);
                grid.Children.Add(action);
            }
            row.Child = grid;
            ResourcesList.Children.Add(row);
        }
    }

    private Task SuspendTabAsync(BrowserTab tab) => SuspendTabGxAsync(tab, "manual");

    private void ResumeTab(BrowserTab tab)
    {
        if (tab.IsClosed || !tab.IsSuspended || !tab.CoreReady) return;
        try { tab.Core.Resume(); } catch { }
        tab.IsSuspended = false;
        SetTabMemoryTarget(tab, CoreWebView2MemoryUsageTargetLevel.Normal);
        App.Log("WAKE tab=" + tab.Id + " reason=manual");
        UpdateTabVisual(tab);
        _ = ApplyForceDarkAfterNavigationAsync(tab);
        _ = ApplyNightModeAfterNavigationAsync(tab);
        if (ResourcesPopup.IsOpen) RefreshResources();
    }

    private void SleepBackgroundBtn_Click(object sender, RoutedEventArgs e)
    {
        foreach (var t in _tabs.Where(t => !t.IsClosed && !ReferenceEquals(t, _activeTab) && !t.IsSuspended && t.CoreReady).ToList())
            _ = SuspendTabAsync(t);
    }

    // ───────────────────────────── интерфейс хрома ─────────────────────────────

    private void BuildTabVisual(BrowserTab tab)
    {
        // Полностью скруглённая вкладка-пилюля, без острых нижних углов.
        var border = new Border
        {
            Width = 190,
            Height = 32,
            Margin = new Thickness(0, 4, 2, 4),
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.Transparent,
            CornerRadius = new CornerRadius(10),
            Cursor = Cursors.Hand,
            Focusable = false
        };

        var grid = new Grid();
        var treeColumn = new ColumnDefinition { Width = new GridLength(0) };
        var faviconColumn = new ColumnDefinition { Width = new GridLength(32) };
        var titleColumn = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
        var actionsColumn = new ColumnDefinition { Width = new GridLength(43) };
        grid.ColumnDefinitions.Add(treeColumn);
        grid.ColumnDefinitions.Add(faviconColumn);
        grid.ColumnDefinitions.Add(titleColumn);
        grid.ColumnDefinitions.Add(actionsColumn);

        // Стрелка ветки дерева вкладок (видна только в боковой ленте у родительских вкладок).
        var treeChevron = new Shapes.Path
        {
            Data = Geometry.Parse("M0,0 L3.2,3.2 L0,6.4"),
            StrokeThickness = 1.2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        treeChevron.SetBinding(Shapes.Shape.StrokeProperty, new Binding("Foreground")
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1)
        });
        var treeToggle = new Button
        {
            Width = 18,
            Height = 22,
            Margin = new Thickness(0),
            Padding = new Thickness(0),
            Style = (Style)FindResource("TabCloseButtonStyle"),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Focusable = false,
            Visibility = Visibility.Collapsed,
            Content = treeChevron
        };
        treeToggle.Click += (_, e) => { e.Handled = true; ToggleTabTreeCollapsed(tab); };
        System.Windows.Automation.AutomationProperties.SetAutomationId(treeToggle, "TreeToggle");
        Grid.SetColumn(treeToggle, 0);
        grid.Children.Add(treeToggle);

        var faviconHost = new Grid { Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var glyph = new TextBlock
        {
            Text = "✦",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var image = new Image { Width = 16, Height = 16, Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed, SnapsToDevicePixels = true };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        faviconHost.Children.Add(glyph);
        faviconHost.Children.Add(image);
        Grid.SetColumn(faviconHost, 1);
        grid.Children.Add(faviconHost);

        var title = new TextBlock
        {
            Text = tab.Title,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(1, 0, 4, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        };
        Grid.SetColumn(title, 2);
        grid.Children.Add(title);

        var muteIcon = new Shapes.Path
        {
            Data = Geometry.Parse(TabAudioMutedGeometry),
            StrokeThickness = 1.1,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false
        };
        muteIcon.SetBinding(Shapes.Shape.StrokeProperty, new Binding("Foreground")
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1)
        });
        var mute = new Button
        {
            Width = 16,
            Height = 20,
            Margin = new Thickness(0),
            Padding = new Thickness(0),
            Style = (Style)FindResource("TabCloseButtonStyle"),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Focusable = false,
            Visibility = Visibility.Collapsed,
            Content = muteIcon
        };
        System.Windows.Automation.AutomationProperties.SetName(mute, "Звук вкладки");
        mute.Click += (_, e) => { e.Handled = true; ToggleTabAudioFromIndicator(tab); };
        var close = new Button
        {
            Width = 20,
            Height = 20,
            Margin = new Thickness(0),
            Style = (Style)FindResource("TabCloseButtonStyle"),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Content = BuildTabCloseIcon()
        };
        close.Click += (_, e) => { e.Handled = true; CloseTab(tab); };
        var tabActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        tabActions.Children.Add(mute);
        tabActions.Children.Add(close);
        Grid.SetColumn(tabActions, 3);
        grid.Children.Add(tabActions);

        border.Child = grid;

        border.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            var prevActive = _activeTab;
            SetActiveTab(tab, false);
            if (e.ClickCount >= 2)
            {
                CancelTabDragIfPending();
                e.Handled = true;
                return;
            }
            BeginTabDragCandidate(tab, border, e, prevActive);
            e.Handled = true;
        };
        border.MouseLeftButtonUp += (_, e) =>
        {
            if (TabDrag_MouseLeftButtonUpForTab(tab, border, e)) e.Handled = true;
        };
        border.MouseMove += (_, e) => TabDrag_MouseMoveForTab(tab, border, e);
        border.LostMouseCapture += (_, _) => TabDrag_LostMouseCaptureForTab(tab, border);
        border.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            CancelTabDragIfPending();
            OpenTabContextMenu(tab);
        };
        border.MouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle) { CloseTab(tab); e.Handled = true; }
        };
        border.MouseEnter += (_, _) =>
        {
            tab.Hovered = true;
            UpdateTabVisual(tab);
            ScheduleTabPreview(tab);
        };
        border.MouseLeave += (_, _) =>
        {
            tab.Hovered = false;
            UpdateTabVisual(tab);
            CancelTabPreview(tab);
        };

        tab.TabVisual = border;
        tab.FaviconImage = image;
        tab.FaviconGlyph = glyph;
        tab.TitleText = title;
        tab.CloseButton = close;
        tab.MuteIcon = muteIcon;
        tab.MuteButton = mute;
        tab.FaviconColumn = faviconColumn;
        tab.TitleColumn = titleColumn;
        tab.ActionsColumn = actionsColumn;
        tab.TreeColumn = treeColumn;
        tab.TreeToggle = treeToggle;
        tab.TreeChevron = treeChevron;
        tab.ActionsPanel = tabActions;
    }

    private static Canvas BuildTabCloseIcon()
    {
        var canvas = new Canvas { Width = 10, Height = 10 };
        var path = new Shapes.Path
        {
            Data = Geometry.Parse("M1.6,1.6 L8.4,8.4 M8.4,1.6 L1.6,8.4"),
            StrokeThickness = 1.15,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
        path.SetBinding(Shapes.Shape.StrokeProperty, new Binding("Foreground")
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1)
        });
        canvas.Children.Add(path);
        return canvas;
    }

    private static string FallbackGlyph(BrowserTab tab)
    {
        if (tab.IsPrivate) return "◐";
        if (tab.IsNewTab) return "✦";
        if (tab.IsInternal)
        {
            if (tab.Url.Contains("view=history", StringComparison.OrdinalIgnoreCase)) return "↺";
            if (tab.Url.Contains("view=downloads", StringComparison.OrdinalIgnoreCase)) return "↓";
            if (tab.Url.Contains("view=bookmarks", StringComparison.OrdinalIgnoreCase)) return "★";
            if (tab.Url.Contains("view=reading", StringComparison.OrdinalIgnoreCase)) return "▤";
            if (tab.Url.Contains("view=clear", StringComparison.OrdinalIgnoreCase)) return "⌫";
            if (tab.Url.Contains("view=extensions", StringComparison.OrdinalIgnoreCase)) return "⬡";
            if (tab.Url.Contains("view=passwords", StringComparison.OrdinalIgnoreCase)) return "⚿";
            if (tab.Url.Contains("view=import", StringComparison.OrdinalIgnoreCase)) return "⇄";
            return "✦";
        }
        try
        {
            if (Uri.TryCreate(tab.Url, UriKind.Absolute, out var u))
            {
                var host = u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host;
                if (host.Length > 0) return char.ToUpperInvariant(host[0]).ToString();
            }
        }
        catch { }
        return "•";
    }

    private void UpdateTabVisual(BrowserTab tab)
    {
        if (tab.TabVisual == null) return;
        var active = ReferenceEquals(_activeTab, tab);

        // Закреплённая вкладка сжимается до одной иконки и остаётся слева.
        var vertical = _settings.VerticalTabs;
        var group = GroupOfTab(tab);
        var treeMode = _settings.TabTree;
        var treeDepth = treeMode ? Math.Min(6, TreeDepth(tab)) : 0;
        if (tab.IsPinned)
        {
            if (vertical)
            {
                tab.TabVisual.Width = 40;
                tab.TabVisual.Height = 32;
                tab.TabVisual.Margin = new Thickness(6, 3, 0, 3);
                tab.TabVisual.HorizontalAlignment = HorizontalAlignment.Left;
                tab.TabVisual.VerticalAlignment = VerticalAlignment.Center;
                tab.FaviconColumn.Width = new GridLength(40);
            }
            else
            {
                tab.TabVisual.Width = 42;
                tab.TabVisual.Height = 32;
                tab.TabVisual.Margin = new Thickness(0, 4, 2, 4);
                tab.TabVisual.HorizontalAlignment = HorizontalAlignment.Left;
                tab.TabVisual.VerticalAlignment = VerticalAlignment.Bottom;
                tab.FaviconColumn.Width = new GridLength(42);
            }
            tab.TitleColumn.Width = new GridLength(0);
            tab.ActionsColumn.Width = new GridLength(0);
            tab.TitleText.Visibility = Visibility.Collapsed;
            tab.ActionsPanel.Visibility = Visibility.Collapsed;
        }
        else if (vertical)
        {
            if (group != null)
            {
                tab.TabVisual.Width = double.NaN;
                tab.TabVisual.Height = 32;
                tab.TabVisual.Margin = new Thickness(4 + treeDepth * 14, 1, 4, 1);
                tab.TabVisual.HorizontalAlignment = HorizontalAlignment.Stretch;
                tab.TabVisual.VerticalAlignment = VerticalAlignment.Center;
                tab.FaviconColumn.Width = new GridLength(28);
                tab.TitleColumn.Width = new GridLength(1, GridUnitType.Star);
                tab.ActionsColumn.Width = new GridLength(36);
            }
            else
            {
                tab.TabVisual.Width = double.NaN;
                tab.TabVisual.Height = 34;
                tab.TabVisual.Margin = new Thickness(5 + treeDepth * 14, 2, 5, 2);
                tab.TabVisual.HorizontalAlignment = HorizontalAlignment.Stretch;
                tab.TabVisual.VerticalAlignment = VerticalAlignment.Center;
                tab.FaviconColumn.Width = new GridLength(30);
                tab.TitleColumn.Width = new GridLength(1, GridUnitType.Star);
                tab.ActionsColumn.Width = new GridLength(38);
            }
            tab.TitleText.Visibility = Visibility.Visible;
            tab.ActionsPanel.Visibility = Visibility.Visible;
        }
        else
        {
            if (group != null)
            {
                var groupIndent = treeDepth > 0 ? Math.Min(36, treeDepth * 10) : 0;
                tab.TabVisual.Width = 176;
                tab.TabVisual.Height = 32;
                tab.TabVisual.Margin = new Thickness(groupIndent, 0, 2, 0);
                tab.TabVisual.HorizontalAlignment = HorizontalAlignment.Left;
                tab.TabVisual.VerticalAlignment = VerticalAlignment.Center;
                tab.FaviconColumn.Width = new GridLength(30);
                tab.TitleColumn.Width = new GridLength(1, GridUnitType.Star);
                tab.ActionsColumn.Width = new GridLength(41);
            }
            else
            {
                var topIndent = treeDepth > 0 ? Math.Min(48, treeDepth * 12) : 0;
                tab.TabVisual.Width = 190 - topIndent;
                tab.TabVisual.Height = 32;
                tab.TabVisual.Margin = new Thickness(topIndent, 4, 2, 4);
                tab.TabVisual.HorizontalAlignment = HorizontalAlignment.Left;
                tab.TabVisual.VerticalAlignment = VerticalAlignment.Bottom;
                tab.FaviconColumn.Width = new GridLength(32);
                tab.TitleColumn.Width = new GridLength(1, GridUnitType.Star);
                tab.ActionsColumn.Width = new GridLength(43);
            }
            tab.TitleText.Visibility = Visibility.Visible;
            tab.ActionsPanel.Visibility = Visibility.Visible;
        }

        if (treeMode && !tab.IsPinned && TreeHasChildren(tab))
        {
            tab.TreeColumn.Width = new GridLength(18);
            tab.TreeToggle.Visibility = Visibility.Visible;
            tab.TreeChevron.Data = Geometry.Parse(tab.TreeCollapsed ? "M0,0 L3.2,3.2 L0,6.4" : "M0,0 L3.2,3.2 L6.4,0");
            tab.TreeToggle.SetResourceReference(Control.ForegroundProperty, active ? "TabTextActiveBrush" : "MutedBrush");
            var treeTip = tab.TreeCollapsed ? "Развернуть ветку" : "Свернуть ветку";
            tab.TreeToggle.ToolTip = treeTip;
            System.Windows.Automation.AutomationProperties.SetName(tab.TreeToggle, treeTip);
        }
        else
        {
            tab.TreeColumn.Width = new GridLength(0);
            tab.TreeToggle.Visibility = Visibility.Collapsed;
        }

        if (active)
        {
            tab.TabVisual.SetResourceReference(Border.BackgroundProperty, "TabActiveBrush");
            tab.TabVisual.SetResourceReference(Border.BorderBrushProperty, "ChromeBorder");
        }
        else if (tab.Hovered)
        {
            tab.TabVisual.SetResourceReference(Border.BackgroundProperty, "HoverBrush");
            tab.TabVisual.BorderBrush = Brushes.Transparent;
        }
        else
        {
            tab.TabVisual.Background = Brushes.Transparent;
            tab.TabVisual.BorderBrush = Brushes.Transparent;
        }

        tab.TitleText.Text = tab.Title;
        tab.TitleText.SetResourceReference(TextBlock.ForegroundProperty, active ? "TabTextActiveBrush" : "TabTextInactiveBrush");
        tab.CloseButton.SetResourceReference(Control.ForegroundProperty, active ? "TabTextActiveBrush" : "MutedBrush");
        tab.CloseButton.Opacity = active ? 0.9 : 0.62;
        if (tab.MuteButton != null)
        {
            // Иконка звука: видна, когда вкладка играет звук или звук выключен; клик — вкл/выкл звук.
            var showAudio = !tab.IsPinned && (tab.IsMuted || tab.IsPlayingAudio);
            tab.MuteButton.Visibility = showAudio ? Visibility.Visible : Visibility.Collapsed;
            if (showAudio)
            {
                var muted = tab.IsMuted;
                var iconState = muted ? "muted" : "playing";
                if (!string.Equals(tab.MuteIcon.Tag as string, iconState, StringComparison.Ordinal))
                {
                    tab.MuteIcon.Data = Geometry.Parse(muted ? TabAudioMutedGeometry : TabAudioPlayingGeometry);
                    tab.MuteIcon.Tag = iconState;
                }
                tab.MuteButton.SetResourceReference(Control.ForegroundProperty, muted ? "MutedBrush" : "AccentInkBrush");
                var audioTip = muted ? "Звук вкладки выключен · нажмите, чтобы включить" : "Звук на вкладке · нажмите, чтобы выключить";
                tab.MuteButton.ToolTip = audioTip;
                System.Windows.Automation.AutomationProperties.SetName(tab.MuteButton, muted ? "Включить звук вкладки" : "Выключить звук вкладки");
                System.Windows.Automation.AutomationProperties.SetHelpText(tab.MuteButton, audioTip);
            }
            else
            {
                tab.MuteButton.ToolTip = null;
            }
        }

        tab.FaviconGlyph.Text = FallbackGlyph(tab);
        if (tab.IsNewTab || tab.IsInternal || tab.FaviconImage.Source == null)
        {
            tab.FaviconGlyph.Visibility = Visibility.Visible;
            tab.FaviconImage.Visibility = Visibility.Collapsed;
        }
        else
        {
            tab.FaviconGlyph.Visibility = Visibility.Collapsed;
            tab.FaviconImage.Visibility = Visibility.Visible;
        }
        tab.FaviconGlyph.SetResourceReference(TextBlock.ForegroundProperty,
            (tab.IsNewTab || tab.IsPrivate) ? "AccentInkBrush" : (active ? "TabTextActiveBrush" : "MutedBrush"));

        var tip = string.IsNullOrWhiteSpace(tab.Title) ? "Новая вкладка" : tab.Title;
        var displayUrl = AddressResolver.DisplayUrl(tab.Url);
        if (!string.IsNullOrWhiteSpace(displayUrl) && !tab.IsNewTab) tip += "\n" + displayUrl;
        if (tab.IsMuted) tip += "\nЗвук выключен";
        else if (tab.IsPlayingAudio) tip += "\nВоспроизводится звук";
        if (tab.IsPinned) tip += "\nЗакреплённая вкладка";
        if (group != null) tip += $"\nГруппа «{group.Name}»{(group.Collapsed ? " · свёрнута" : "")}";
        if (treeMode)
        {
            var treeLevel = TreeDepth(tab);
            if (treeLevel > 0) tip += $"\nДочерняя вкладка (уровень {treeLevel})";
            var kidCount = TreeChildren(tab).Count;
            if (kidCount > 0) tip += $"\nВетка: {TabsWordRu(kidCount)}{(tab.TreeCollapsed ? " · свёрнута" : "")}";
        }
        if (tab.IsPrivate) tip += "\nПриватная вкладка · история не сохраняется";
        if (tab.IsSuspended) tip += "\nСпящая вкладка · клик, чтобы разбудить";
        if (IsSplitActive && (ReferenceEquals(tab, _splitLeft) || ReferenceEquals(tab, _splitRight))) tip += "\nРазделённый экран";
        tab.TabVisual.ToolTip = tip;
        var sleeping = tab.IsSuspended;
        tab.TitleText.Opacity = sleeping ? 0.55 : 1.0;
        tab.FaviconImage.Opacity = sleeping ? 0.4 : 1.0;
        tab.FaviconGlyph.Opacity = sleeping ? 0.4 : 1.0;
    }

    private void UpdateTabsUi()
    {
        foreach (var tab in _tabs) UpdateTabVisual(tab);
    }

    private void UpdateAddressFromTab()
    {
        var text = AddressResolver.DisplayUrl(_activeTab?.Url);
        if (AddressBox.Text != text) AddressBox.Text = text;
        AddressPlaceholder.Visibility = string.IsNullOrEmpty(AddressBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        QueueSnowChromeRefresh();
    }

    private void UpdateWindowTitle()
    {
        if (_activeTab == null) { Title = "ASTRA"; return; }
        if (_activeTab.IsPrivate)
        {
            Title = _activeTab.IsNewTab ? "ASTRA — приватная вкладка" : $"{_activeTab.Title} — ASTRA (приватно)";
            return;
        }
        Title = _activeTab.IsNewTab || string.IsNullOrWhiteSpace(_activeTab.Title) || _activeTab.Title == "Новая вкладка"
            ? "ASTRA — новая вкладка"
            : $"{_activeTab.Title} — ASTRA";
    }

    private void UpdateNavButtons()
    {
        var ready = _activeTab != null && _activeTab.CoreReady;
        var canBack = false;
        var canForward = false;
        if (ready)
        {
            try { canBack = _activeTab!.Core.CanGoBack; canForward = _activeTab.Core.CanGoForward; } catch { }
        }
        BackBtn.IsEnabled = canBack;
        FwdBtn.IsEnabled = canForward;
        ReloadBtn.IsEnabled = _activeTab != null;
        HomeBtn.IsEnabled = _activeTab != null;
    }

    private void UpdateShieldUi()
    {
        ShieldCount.Text = _blockedTotal > 0 ? _blockedTotal.ToString() : "0";
        ShieldBtn.ToolTip = _blockedTotal > 0
            ? $"Расширения и скрипты · ASTRA Protect: заблокировано запросов — {_blockedTotal}"
            : "Расширения и скрипты · ASTRA Protect: реклама и трекеры блокируются";
    }

    private void UpdateLoadingUi()
    {
        if (_activeTab != null && _activeTab.IsLoading) StartLoadingIndicator();
        else StopLoadingIndicator();
    }

    private void StartLoadingIndicator()
    {
        if (!_initialized) return;
        var width = Math.Max(900, ContentHost.ActualWidth + 200);
        _loadAnim = new DoubleAnimation(-170, width, TimeSpan.FromMilliseconds(1100)) { RepeatBehavior = RepeatBehavior.Forever };
        LoadBarTransform.BeginAnimation(TranslateTransform.XProperty, _loadAnim);
        LoadBar.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(100)));
    }

    private void StopLoadingIndicator()
    {
        LoadBarTransform.BeginAnimation(TranslateTransform.XProperty, null);
        LoadBar.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(220)));
    }

    private void FocusAddressBar()
    {
        if (_isContentFullscreen)
        {
            // В полноэкранном видео адресная строка скрыта: корректно выходим из
            // полноэкранного режима (и просим страницу выйти из HTML5 fullscreen),
            // затем фокусируем поле адреса.
            RequestPageExitFullscreen();
            SetContentFullscreen(false);
        }
        AddressBox.Focus();
        AddressBox.SelectAll();
    }

    // ───────────────────────────── обработчики XAML ─────────────────────────────

    private void NewTabBtn_Click(object sender, RoutedEventArgs e) => _ = CreateTabAsync(NewTabUrl(), activate: true);

    private void BackBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab?.CoreReady == true) { try { if (_activeTab.Core.CanGoBack) _activeTab.Core.GoBack(); } catch { } }
    }

    private void FwdBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab?.CoreReady == true) { try { if (_activeTab.Core.CanGoForward) _activeTab.Core.GoForward(); } catch { } }
    }

    private void ReloadBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab?.CoreReady == true) { try { _activeTab.Core.Reload(); } catch { } }
    }

    /// <summary>Перезагрузка активной вкладки в обход кэша (Ctrl+Shift+R / Ctrl+F5).</summary>
    private async Task HardReloadActiveTabAsync()
    {
        var tab = _activeTab;
        if (tab == null || tab.IsClosed || !tab.CoreReady) return;
        try
        {
            App.Log("HARD RELOAD tab=" + tab.Id + " url=" + tab.Url);
            await tab.Core.CallDevToolsProtocolMethodAsync("Page.reload", "{\"ignoreCache\":true}");
        }
        catch (Exception ex)
        {
            App.Log("HARD RELOAD: " + ex.Message);
            try { if (!tab.IsClosed && tab.CoreReady) tab.Core.Reload(); } catch { }
        }
    }

    /// <summary>Просит активную страницу выйти из HTML5 fullscreen (если она в нём).</summary>
    private void RequestPageExitFullscreen()
    {
        var t = _activeTab;
        if (t == null || t.IsClosed || !t.CoreReady) return;
        try
        {
            if (t.Core.ContainsFullScreenElement)
                _ = ExecuteScriptSafe(t, "document.fullscreenElement && document.exitFullscreen && document.exitFullscreen().catch(function(){});");
        }
        catch { }
    }

    /// <summary>Полноэкранный режим окна (F11): скрывает панели и разворачивает окно на весь монитор.</summary>
    private void ToggleFullscreenMode()
    {
        if (_isContentFullscreen)
        {
            // Если видео развёрнуто самой страницей — просим её выйти из fullscreen,
            // чтобы плеер не остался растянутым под возвращённой панелью вкладок.
            RequestPageExitFullscreen();
            SetContentFullscreen(false);
        }
        else
        {
            SetContentFullscreen(true);
        }
        App.Log("FULLSCREEN mode on=" + (_isContentFullscreen ? "1" : "0"));
    }

    private void HomeBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab == null || !_activeTab.CoreReady) return;
        _addressEditing = false;
        NavigateTab(_activeTab, NewTabUrl());
        FocusActiveContent();
    }

    private void TabsHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // «+» всегда сразу после вкладок; при переполнении лента вкладок сжимается и прокручивается.
        const double plusWidth = 36;
        TabScroll.MaxWidth = Math.Max(0, TabsHost.ActualWidth - plusWidth);
    }

    private void TabScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (TabScroll.ScrollableWidth <= 0) return;
        TabScroll.ScrollToHorizontalOffset(Math.Clamp(TabScroll.HorizontalOffset - e.Delta, 0, TabScroll.ScrollableWidth));
        e.Handled = true;
    }

    private void AddressBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _addressEditing = true;
        AddressBorder.SetResourceReference(Border.BorderBrushProperty, "AccentInkBrush");
        AddressBox.SelectAll();
        OnOmniboxGotFocus();
    }

    private void AddressBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        CloseOmnibox();
        _addressEditing = false;
        AddressBorder.SetResourceReference(Border.BorderBrushProperty, "ChromeBorder");
        UpdateAddressFromTab();
    }

    private void AddressBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!AddressBox.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            FocusAddressBar();
        }
    }

    private void AddressBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        AddressPlaceholder.Visibility = string.IsNullOrEmpty(AddressBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        OnOmniboxTextChanged(e);
    }

    private void AddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (HandleOmniboxKeyDown(e)) return;
        if (e.Key == Key.Escape)
        {
            _addressEditing = false;
            UpdateAddressFromTab();
            FocusActiveContent();
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        var raw = AddressBox.Text.Trim();
        if (raw.Length == 0)
        {
            _addressEditing = false;
            UpdateAddressFromTab();
            FocusActiveContent();
            return;
        }
        var url = AddressResolver.Resolve(raw, _settings.Engine, NewTabUrl(), _settings.CustomSearchEngines);
        _addressEditing = false;
        if (_activeTab != null && url != null)
        {
            AddressBox.Text = AddressResolver.DisplayUrl(url);
            NavigateTab(_activeTab, url);
            FocusActiveContent();
        }
    }

    private void ThemeBtn_Click(object sender, RoutedEventArgs e)
    {
        _settings.Theme = _settings.Theme == "light" ? "dark" : "light";
        SettingsStore.Save(_settings);
        ApplyChromeTheme();
        BroadcastSettingsToNewTabs();
    }

    private void ShieldBtn_Click(object sender, RoutedEventArgs e) => _ = CreateTabAsync(InternalUrl("extensions"), activate: true);

    private void MenuBtn_Click(object sender, RoutedEventArgs e)
    {
        if (ConsumeTriggerToggleClose(MenuPopup)) return;
        if (MenuPopup.IsOpen) { MenuPopup.IsOpen = false; return; }
        HideLinkPreview();
        CloseOmnibox();
        HideSiteInfoPopup();
        HideReadAloudPopup();
        HideQrPopup();
        if (GesturesPopup != null && GesturesPopup.IsOpen) GesturesPopup.IsOpen = false;
        RebuildGmMenu();
        UpdateReadingUi();
        UpdateGxUi();
        UpdateWorkspaceUi();
        UpdateClosedTabsMenuUi();
        UpdateMediaUi();
        UpdateReadAloudUi();
        UpdateGesturesUi();
        ApplyMenuTab();
        try
        {
            // Окно меню шире прежнего: правый край держим по кнопке, высоту — по окну.
            MenuPopup.HorizontalOffset = Math.Min(-8, MenuBtn.ActualWidth - 480 + 4);
            MenuScroll.MaxHeight = Math.Max(140, ActualHeight - 200);
        }
        catch { }
        MenuPopup.IsOpen = true;
    }

    private string _menuTab = "main";

    private void MenuTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement el && el.Tag is string id) _menuTab = id;
        ApplyMenuTab();
    }

    /// <summary>Переключает раздел меню: «Главное», «Вкладки», «Чтение», «Вид», «Инструменты», «Данные».</summary>
    private void ApplyMenuTab()
    {
        var id = _menuTab is "main" or "tabs" or "read" or "view" or "tools" or "data" ? _menuTab : "main";
        _menuTab = id;
        if (MenuTabMain == null || MenuPanelMain == null) return;
        MenuTabMain.IsChecked = id == "main";
        MenuTabTabs.IsChecked = id == "tabs";
        MenuTabRead.IsChecked = id == "read";
        MenuTabView.IsChecked = id == "view";
        MenuTabTools.IsChecked = id == "tools";
        MenuTabData.IsChecked = id == "data";
        MenuPanelMain.Visibility = id == "main" ? Visibility.Visible : Visibility.Collapsed;
        MenuPanelTabs.Visibility = id == "tabs" ? Visibility.Visible : Visibility.Collapsed;
        MenuPanelRead.Visibility = id == "read" ? Visibility.Visible : Visibility.Collapsed;
        MenuPanelView.Visibility = id == "view" ? Visibility.Visible : Visibility.Collapsed;
        MenuPanelTools.Visibility = id == "tools" ? Visibility.Visible : Visibility.Collapsed;
        MenuPanelData.Visibility = id == "data" ? Visibility.Visible : Visibility.Collapsed;
        try { MenuScroll?.ScrollToVerticalOffset(0); } catch { }
    }

    private void MenuNewTab_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        _ = CreateTabAsync(NewTabUrl(), activate: true);
    }

    private void MenuHistory_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        _ = CreateTabAsync(InternalUrl("history"), activate: true);
    }

    private void MenuDownloads_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        _ = CreateTabAsync(InternalUrl("downloads"), activate: true);
    }

    private void MenuPrivate_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        _ = CreateTabAsync(AddressResolver.BuildNewTabUrl(_settings, false, isPrivate: true), activate: true, isPrivate: true);
    }

    private void MenuBookmarksBar_Click(object sender, RoutedEventArgs e)
    {
        CycleBookmarksBarMode();
    }

    private void MenuResources_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        RefreshResources();
        ResourcesPopup.HorizontalOffset = -312;
        ResourcesPopup.IsOpen = true;
        UpdateBackgroundTimers();
    }

    private async void MenuSettings_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        await OpenNewTabSettingsAsync();
    }

    private async Task OpenNewTabSettingsAsync()
    {
        if (_activeTab != null && _activeTab.IsNewTab && _activeTab.CoreReady)
        {
            await ExecuteScriptSafe(_activeTab,
                "(function(){var b=document.getElementById('openSettings'); if(b && !document.getElementById('drawer').classList.contains('open')) b.click();})();");
        }
        else
        {
            await CreateTabAsync(NewTabSettingsUrl(), activate: true);
        }
    }

    private void OpenNewTabSettings() => _ = OpenNewTabSettingsAsync();

    private void MenuAbout_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        try
        {
            var about = new AboutWindow { Owner = this };
            about.ShowDialog();
        }
        catch (Exception ex)
        {
            App.Log("ABOUT: " + ex.Message);
        }
    }

    private void MenuExit_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        Close();
    }
}
