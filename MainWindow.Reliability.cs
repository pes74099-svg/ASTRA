using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Astra.Services;
using Microsoft.Web.WebView2.Core;
using WebView2 = Microsoft.Web.WebView2.Wpf.WebView2;

namespace Astra;

/// <summary>
/// Надёжность Batch 8: восстановление вкладок после сбоя процессов WebView2,
/// приостановка фоновых таймеров/анимаций в свёрнутом окне, блокировка внешних
/// протоколов и безопасная фоновая уборка временных файлов/логов.
/// </summary>
public partial class MainWindow
{
    private readonly Dictionary<Guid, int> _recoveryAttempts = new();
    private readonly Dictionary<Guid, long> _recoveryWindowStart = new();
    private bool _backgroundThrottled;
    private long _lastHousekeepingTicks;

    // ───────────────────────────── ProcessFailed / восстановление вкладок ─────────────────────────────

    private void OnCoreProcessFailed(BrowserTab tab, CoreWebView2ProcessFailedEventArgs e)
    {
        try
        {
            App.Log($"PROCESS FAILED tab={tab.Id} kind={e.ProcessFailedKind} exit={e.ExitCode}");
        }
        catch { }
        if (tab.IsClosed || _isClosing) return;

        try
        {
            switch (e.ProcessFailedKind)
            {
                case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                    // Процесс браузера WebView2 завершился — контрол уже не оживить перезагрузкой.
                    _ = RecreateWebViewAsync(tab, "BrowserProcessExited");
                    break;
                case CoreWebView2ProcessFailedKind.RenderProcessUnresponsive:
                    _ = RecoverTabAsync(tab, "RenderProcessUnresponsive", 500);
                    break;
                case CoreWebView2ProcessFailedKind.RenderProcessExited:
                    _ = RecoverTabAsync(tab, "RenderProcessExited", 300);
                    break;
                case CoreWebView2ProcessFailedKind.FrameRenderProcessExited:
                    // Упал встроенный фрейм (например, плеер). Перезагружаем только видимую вкладку,
                    // чтобы не дёргать фон из-за рекламных фреймов.
                    if (ReferenceEquals(tab, _activeTab) || (IsSplitActive && (ReferenceEquals(tab, _splitLeft) || ReferenceEquals(tab, _splitRight))))
                        _ = RecoverTabAsync(tab, "FrameRenderProcessExited", 700);
                    break;
                default:
                    // GPU/utility/sandbox процессы WebView2 пересоздаёт сам — просто фиксируем в логе.
                    break;
            }
        }
        catch (Exception ex)
        {
            App.Log("PROCESS FAILED HANDLER: " + ex.Message);
        }
    }

    private bool TryReserveRecovery(BrowserTab tab)
    {
        var now = Environment.TickCount64;
        if (_recoveryAttempts.Count > 32)
        {
            // Записи по давно закрытым вкладкам не должны копиться всю сессию.
            foreach (var key in _recoveryAttempts.Keys.ToList())
            {
                if (key == tab.Id) continue;
                var started = _recoveryWindowStart.TryGetValue(key, out var s) ? s : 0;
                if (now - started > 60_000)
                {
                    _recoveryAttempts.Remove(key);
                    _recoveryWindowStart.Remove(key);
                }
            }
        }
        if (!_recoveryWindowStart.TryGetValue(tab.Id, out var start) || now - start > 60_000)
        {
            _recoveryWindowStart[tab.Id] = now;
            _recoveryAttempts[tab.Id] = 0;
        }
        if (_recoveryAttempts[tab.Id] >= 3)
        {
            App.Log($"RECOVERY LIMIT tab={tab.Id}");
            return false;
        }
        _recoveryAttempts[tab.Id]++;
        return true;
    }

    private async Task RecoverTabAsync(BrowserTab tab, string reason, int delayMs)
    {
        if (tab.IsClosed || _isClosing) return;
        if (!TryReserveRecovery(tab)) return;

        // Адрес вкладки — источник истины: страница ошибки не должна его затирать.
        var url = (tab.Url ?? "").Trim();
        if (url.StartsWith("chrome-error://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("edge-error://", StringComparison.OrdinalIgnoreCase))
            url = "";
        if (string.IsNullOrWhiteSpace(url))
            url = NewTabUrl();

        try { await Task.Delay(delayMs); } catch { }
        if (tab.IsClosed || _isClosing) return;

        try
        {
            if (tab.View?.CoreWebView2 == null)
            {
                await RecreateWebViewAsync(tab, reason);
                return;
            }

            tab.Url = url;
            var core = tab.Core;
            var src = "";
            try { src = core.Source ?? ""; } catch { }
            var onErrorPage = src.StartsWith("chrome-error://", StringComparison.OrdinalIgnoreCase) ||
                              src.StartsWith("edge-error://", StringComparison.OrdinalIgnoreCase);
            App.Log($"RECOVERY reload tab={tab.Id} reason={reason} onErrorPage={onErrorPage} url={url}");
            if (onErrorPage || string.IsNullOrWhiteSpace(src))
                core.Navigate(url);
            else
                core.Reload();
        }
        catch (Exception ex)
        {
            App.Log($"RECOVERY reload failed tab={tab.Id}: {ex.Message}");
            await RecreateWebViewAsync(tab, reason + "/reload-failed");
        }
    }

    /// <summary>Пересоздаёт WebView2-контрол вкладки, сохраняя URL, вкладку, группу и место в split-view.</summary>
    private async Task RecreateWebViewAsync(BrowserTab tab, string reason)
    {
        if (tab.IsClosed || _isClosing || _env == null) return;
        if (!TryReserveRecovery(tab)) return;

        var url = (tab.Url ?? "").Trim();
        if (string.IsNullOrWhiteSpace(url) || url.StartsWith("chrome-error://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("edge-error://", StringComparison.OrdinalIgnoreCase))
            url = NewTabUrl();
        App.Log($"RECOVERY recreate tab={tab.Id} reason={reason} url={url}");

        var oldView = tab.View;
        var visibility = Visibility.Collapsed;
        var column = 0;
        try
        {
            if (oldView != null)
            {
                visibility = oldView.Visibility;
                column = Grid.GetColumn(oldView);
            }
        }
        catch { }

        await Task.Delay(150);
        if (tab.IsClosed || _isClosing) return;

        var view = new SafeWebView2 { Visibility = visibility, Focusable = true };
        try
        {
            view.DefaultBackgroundColor = _settings.Theme == "light"
                ? System.Drawing.Color.FromArgb(255, 255, 255, 255)
                : (_settings.Theme == "amoled" ? System.Drawing.Color.FromArgb(255, 0, 0, 0) : System.Drawing.Color.FromArgb(255, 14, 14, 12));
        }
        catch { }
        try { Grid.SetColumn(view, column); } catch { }
        view.GotFocus += (_, _) => SafeWebViewEvent(tab, "GotFocus", () => OnTabViewGotFocus(tab));

        tab.View = view;
        tab.CoreReady = false;
        tab.IsSuspended = false;
        tab.Url = url;
        tab.IsNewTab = IsNewTabUrl(url);
        tab.IsInternal = AddressResolver.IsInternalUri(url);
        try { ContentHost.Children.Add(view); } catch { }

        try
        {
            if (tab.IsPrivate)
            {
                var opts = _env.CreateCoreWebView2ControllerOptions();
                opts.IsInPrivateModeEnabled = true;
                await view.EnsureCoreWebView2Async(_env, opts);
            }
            else
            {
                var env = _env;
                var containerId = SanitizeContainerId(tab.ContainerId);
                if (containerId.Length > 0)
                {
                    env = await GetEnvironmentForContainerAsync(containerId);
                    if (env == null)
                    {
                        App.Log($"RECOVERY container env unavailable tab={tab.Id} container={containerId}");
                        try { DisposeTabView(view); } catch { }
                        tab.View = oldView!;
                        if (oldView != null)
                        {
                            try { tab.CoreReady = oldView.CoreWebView2 != null; } catch { tab.CoreReady = false; }
                            try { ContentHost.Children.Add(oldView); } catch { }
                        }
                        return;
                    }
                }
                await view.EnsureCoreWebView2Async(env);
            }
        }
        catch (Exception ex)
        {
            App.Log($"RECOVERY recreate failed tab={tab.Id}: {ex.Message}");
            try { DisposeTabView(view); } catch { }
            // Возвращаем старый контрол, чтобы вкладка не осталась пустой.
            tab.View = oldView!;
            if (oldView != null)
            {
                try { tab.CoreReady = oldView.CoreWebView2 != null; } catch { tab.CoreReady = false; }
                try { ContentHost.Children.Add(oldView); } catch { }
            }
            return;
        }

        if (tab.IsClosed || _isClosing)
        {
            try { DisposeTabView(view); } catch { }
            return;
        }

        tab.CoreReady = true;
        tab.InitTask = null;
        tab.PendingUrl = null;
        try { view.ZoomFactorChanged += (_, _) => SafeWebViewEvent(tab, "ZoomFactorChanged", () => OnTabZoomFactorChanged(tab)); } catch { }
        try { await ConfigureCoreAsync(tab, view.CoreWebView2); }
        catch (Exception ex) { App.Log("RECOVERY CONFIGURE ERROR: " + ex.Message); }
        if (tab.IsClosed || _isClosing) return;

        try
        {
            if (oldView != null && !ReferenceEquals(oldView, view))
            {
                DisposeTabView(oldView);
            }
        }
        catch { }

        if (IsSplitActive)
        {
            ApplySplitLayout();
        }
        else
        {
            try { Grid.SetColumn(view, 0); } catch { }
            view.Visibility = ReferenceEquals(tab, _activeTab) ? Visibility.Visible : Visibility.Collapsed;
        }

        if (tab.TitleText != null)
        {
            tab.Title = tab.IsNewTab ? "Новая вкладка" : (tab.IsInternal ? InternalTitle(url) : "Загрузка…");
            tab.TitleText.Text = tab.Title;
        }
        NavigateTab(tab, url);
        UpdateTabVisual(tab);
        if (ReferenceEquals(tab, _activeTab))
        {
            UpdateAddressFromTab();
            UpdateNavButtons();
        }
        try { App.Log($"RECOVERY OK tab={tab.Id}"); } catch { }
    }

    // ───────────────────────────── внешние протоколы и защита от «шторма» попапов ─────────────────────────────

    private readonly Dictionary<Guid, List<long>> _newWindowTimes = new();

    private bool AllowNewWindowRate(Guid tabId)
    {
        var now = Environment.TickCount64;
        if (_newWindowTimes.Count > 32)
        {
            // Подчищаем устаревшие записи (вкладка могла быть уже закрыта).
            foreach (var key in _newWindowTimes.Keys.ToList())
            {
                if (key == tabId) continue;
                var times = _newWindowTimes[key];
                times.RemoveAll(t => now - t > 3000);
                if (times.Count == 0) _newWindowTimes.Remove(key);
            }
        }
        if (!_newWindowTimes.TryGetValue(tabId, out var list))
        {
            list = new List<long>();
            _newWindowTimes[tabId] = list;
        }
        list.RemoveAll(t => now - t > 3000);
        if (list.Count >= 5) return false;
        list.Add(now);
        return true;
    }

    private void OnLaunchingExternalUriScheme(BrowserTab tab, CoreWebView2LaunchingExternalUriSchemeEventArgs e)
    {
        try
        {
            // Страница не должна без явного подтверждения запускать сторонние приложения
            // (tg:, steam:, ms-*, mailto:, custom-протоколы и т.п.).
            e.Cancel = true;
            App.Log($"EXTERNAL SCHEME BLOCKED tab={tab.Id} uri={e.Uri}");
        }
        catch { }
        try
        {
            if (!tab.IsClosed && ReferenceEquals(tab, _activeTab))
                ShowPageToast(tab, "Внешняя ссылка заблокирована");
        }
        catch { }
    }

    // ───────────────────────────── медиа-клавиши ─────────────────────────────

    private const int AppCommandMediaStop = 13;
    private const int AppCommandMediaPlayPause = 14;
    private const int AppCommandMediaPlay = 46;
    private const int AppCommandMediaPause = 47;

    private void HandleMediaAppCommand(IntPtr lParam, ref bool handled)
    {
        try
        {
            var cmd = (int)((lParam.ToInt64() >> 16) & 0x0FFF);
            switch (cmd)
            {
                case AppCommandMediaPlayPause:
                    handled = true;
                    _ = ExecuteActiveMediaCommandAsync(MediaScript("toggle"));
                    break;
                case AppCommandMediaPlay:
                    handled = true;
                    _ = ExecuteActiveMediaCommandAsync(MediaScript("play"));
                    break;
                case AppCommandMediaPause:
                    handled = true;
                    _ = ExecuteActiveMediaCommandAsync(MediaScript("pause"));
                    break;
                case AppCommandMediaStop:
                    handled = true;
                    _ = ExecuteActiveMediaCommandAsync(MediaScript("stop"));
                    break;
            }
        }
        catch { }
    }

    /// <summary>
    /// Скрипт управления активным медиа: выбирает играющий элемент, иначе самый крупный
    /// &lt;video&gt;, иначе &lt;audio&gt;. Поддерживает и видео, и аудио-плееры.
    /// </summary>
    private static string MediaScript(string action)
    {
        const string prelude =
            "var vs=Array.prototype.slice.call(document.querySelectorAll('video,audio'));" +
            "if(!vs.length)return 'none';" +
            "var v=null;for(var i=0;i<vs.length;i++){if(!vs[i].paused){v=vs[i];break;}}" +
            "if(!v){var best=0;for(var j=0;j<vs.length;j++){if(vs[j].tagName==='VIDEO'){var r=vs[j].getBoundingClientRect();var a=r.width*r.height;if(a>best){best=a;v=vs[j];}}}}" +
            "if(!v){for(var k=0;k<vs.length;k++){if(vs[k].tagName==='AUDIO'){v=vs[k];break;}}}" +
            "if(!v)v=vs[0];";
        var body = action switch
        {
            "play" => "if(v.paused){var p=v.play();if(p&&p.catch)p.catch(function(){});return 'play';}return 'already';",
            "pause" => "if(!v.paused){v.pause();return 'pause';}return 'already';",
            "stop" => "for(var i=0;i<vs.length;i++){try{vs[i].pause();}catch(_){}}return 'pause-all';",
            _ => "if(v.paused){var p=v.play();if(p&&p.catch)p.catch(function(){});return 'play';}v.pause();return 'pause';"
        };
        return "(function(){try{" + prelude + body + "}catch(_){return 'err';}})()";
    }

    private async Task ExecuteActiveMediaCommandAsync(string script)
    {
        var tab = _activeTab;
        if (tab == null || tab.IsClosed || !tab.CoreReady) return;
        try
        {
            await tab.Core.ExecuteScriptAsync(script);
        }
        catch (Exception ex)
        {
            if (!tab.IsClosed) App.Log("MEDIA KEY: " + ex.Message);
        }
    }

    // ───────────────────────────── фоновый режим и уборка ─────────────────────────────

    private void UpdateBackgroundActivity()
    {
        if (!_initialized) return;
        var hidden = WindowState == WindowState.Minimized || !IsVisible;
        if (hidden == _backgroundThrottled) return;
        _backgroundThrottled = hidden;
        try
        {
            if (hidden)
            {
                _memTimer?.Stop();
                _gxTimer?.Stop();
            }
            else
            {
                _memTimer?.Start();
                _gxTimer?.Start();
                if (ResourcesPopup != null && ResourcesPopup.IsOpen) RefreshResources();
                MaybeRunHousekeeping();
            }
        }
        catch { }

        // Живые обои новой вкладки не крутятся, пока окно свёрнуто/скрыто; при разворачивании
        // возобновляем только видимые вкладки (фоновые и вкладки вне split остаются на паузе).
        SyncNewTabParticles();
    }

    private void SyncNewTabParticles()
    {
        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || !t.CoreReady || !t.IsNewTab) continue;
            var pause = ShouldPauseNewTabParticles(t);
            _ = ExecuteScriptSafe(t, $"window.__astraPauseParticles && window.__astraPauseParticles({(pause ? "true" : "false")});");
        }
    }

    private bool IsTabVisibleForParticles(BrowserTab tab)
    {
        if (tab.IsClosed) return false;
        if (ReferenceEquals(tab, _activeTab)) return true;
        return IsSplitActive && (ReferenceEquals(tab, _splitLeft) || ReferenceEquals(tab, _splitRight));
    }

    private bool ShouldPauseNewTabParticles(BrowserTab tab)
    {
        return _settings.BatterySaver || WindowState == WindowState.Minimized || !IsVisible || _backgroundThrottled || !IsTabVisibleForParticles(tab);
    }

    private void MaybeRunHousekeeping()
    {
        var now = Environment.TickCount64;
        if (_lastHousekeepingTicks != 0 && now - _lastHousekeepingTicks < 6 * 60 * 60 * 1000L) return;
        _lastHousekeepingTicks = now;
        try
        {
            var tmp = SettingsStore.TempDir;
            if (Directory.Exists(tmp))
            {
                foreach (var f in Directory.EnumerateFiles(tmp))
                {
                    try
                    {
                        if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > TimeSpan.FromHours(24)) File.Delete(f);
                    }
                    catch { }
                }
            }

            // Лог не должен расти бесконечно: при превышении 2 МБ оставляем хвост 512 КБ.
            var logPath = Path.Combine(SettingsStore.DataDir, "logs", "astra.log");
            if (File.Exists(logPath))
            {
                var info = new FileInfo(logPath);
                if (info.Length > 2 * 1024 * 1024)
                {
                    var tail = ReadFileTail(logPath, 512 * 1024);
                    if (tail != null) AtomicFile.WriteAllText(logPath, tail, updateBackup: false);
                }
            }
        }
        catch { }
    }

    private static string? ReadFileTail(string path, int maxBytes)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length <= maxBytes) return null;
            fs.Seek(-maxBytes, SeekOrigin.End);
            var buffer = new byte[maxBytes];
            var read = fs.Read(buffer, 0, buffer.Length);
            if (read <= 0) return null;
            var text = Encoding.UTF8.GetString(buffer, 0, read);
            var nl = text.IndexOf('\n');
            if (nl >= 0 && nl < text.Length - 1) text = text[(nl + 1)..];
            return text;
        }
        catch
        {
            return null;
        }
    }
}
