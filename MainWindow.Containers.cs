using System.IO;
using System.Text.RegularExpressions;
using Astra.Services;
using Microsoft.Web.WebView2.Core;

namespace Astra;

/// <summary>
/// Изолированные профили рабочих пространств и ленивая инициализация вкладок.
///
/// Контейнер — это отдельная папка пользовательских данных WebView2
/// (WebView2/containers/&lt;id&gt;), поэтому cookies, кэш, localStorage и входы
/// одного пространства не видны другим. Пустой ContainerId означает общий
/// профиль — так старые workspaces.json продолжают работать без миграции.
///
/// Аппаратное ускорение WebView2 намеренно не отключается: мы не добавляем
/// --disable-gpu/--disable-gpu-compositing. Дополнительные аргументы браузера
/// ограничены политикой автозапуска медиа и (только в QA) отладочным портом.
/// </summary>
public partial class MainWindow
{
    private static readonly Regex ContainerIdRegex = new("[^a-z0-9_-]", RegexOptions.Compiled);

    private static string SanitizeContainerId(string? value)
    {
        var id = ContainerIdRegex.Replace((value ?? "").Trim().ToLowerInvariant(), "");
        return id.Length > 24 ? id[..24] : id;
    }

    /// <summary>Контейнер активного рабочего пространства (пусто — общий профиль).</summary>
    private string ActiveContainerId()
    {
        if (!_workspacesReady || _workspaces.Count == 0) return "";
        return SanitizeContainerId(ActiveWorkspace().ContainerId);
    }

    private static CoreWebView2EnvironmentOptions BuildEnvironmentOptions(int cdpOffset)
    {
        // GPU: аппаратное ускорение не отключаем. Эти аргументы не влияют на композитинг
        // и не маскируют проблемы производительности, которые нужно профилировать.
        var browserArgs = "--autoplay-policy=no-user-gesture-required";
        var cdpText = Environment.GetEnvironmentVariable("ASTRA_CDP_PORT");
        if (int.TryParse(cdpText, out var cdpPort) && cdpPort > 0 && cdpPort + cdpOffset <= 65535)
            browserArgs += $" --remote-debugging-port={cdpPort + cdpOffset} --remote-allow-origins=*";
        return new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = browserArgs };
    }

    private static async Task<CoreWebView2Environment> CreateWebViewEnvironmentAsync(string dataDir, int cdpOffset)
    {
        Directory.CreateDirectory(dataDir);
        return await CoreWebView2Environment.CreateAsync(null, dataDir, BuildEnvironmentOptions(cdpOffset));
    }

    /// <summary>
    /// Возвращает окружение для контейнера, создавая его лениво и переиспользуя.
    /// null — контейнер недоступен (вкладку нельзя открывать в общем профиле,
    /// иначе изоляция будет нарушена молча).
    /// </summary>
    private async Task<CoreWebView2Environment?> GetEnvironmentForContainerAsync(string? containerId)
    {
        var id = SanitizeContainerId(containerId);
        if (id.Length == 0) return _env;
        if (_containerEnvs.TryGetValue(id, out var cached)) return cached;

        await _containerEnvGate.WaitAsync();
        try
        {
            if (_containerEnvs.TryGetValue(id, out cached)) return cached;
            var dir = Path.Combine(SettingsStore.WebViewDataDir, "containers", id);
            Directory.CreateDirectory(dir);
            var offset = ++_containerCdpSeq;
            App.Log($"CONTAINER ENV create id={id} dir={dir} cdpOffset={offset}");
            var created = await CreateWebViewEnvironmentAsync(dir, offset);
            _containerEnvs[id] = created;
            return created;
        }
        catch (Exception ex)
        {
            App.Log("CONTAINER ENV ERROR: " + ex);
            return null;
        }
        finally
        {
            _containerEnvGate.Release();
        }
    }

    /// <summary>
    /// Создаёт CoreWebView2 вкладки ровно один раз. Фоновые вкладки вызывают её
    /// при первом показе, поэтому восстановление сессии не поднимает сеть и
    /// рендереры для всех вкладок сразу.
    /// </summary>
    private Task<bool> EnsureTabInitializedAsync(BrowserTab tab)
    {
        if (tab.IsClosed) return Task.FromResult(false);
        if (tab.CoreReady) return Task.FromResult(true);
        if (tab.InitTask != null) return tab.InitTask;
        tab.InitTask = InitializeTabCoreAsync(tab);
        return tab.InitTask;
    }

    private async Task<bool> InitializeTabCoreAsync(BrowserTab tab)
    {
        if (tab.IsClosed || _isClosing || tab.View == null || _env == null) return false;
        var view = tab.View;
        var env = _env;

        if (!tab.IsPrivate)
        {
            var containerId = SanitizeContainerId(tab.ContainerId);
            if (containerId.Length > 0)
            {
                var containerEnv = await GetEnvironmentForContainerAsync(containerId);
                if (containerEnv == null)
                {
                    tab.InitTask = null;
                    if (ReferenceEquals(tab, _activeTab))
                        ShowPageToast(tab, "Изолированный профиль пространства недоступен");
                    return false;
                }
                env = containerEnv;
            }
        }

        try
        {
            if (tab.IsPrivate)
            {
                try
                {
                    var controllerOptions = env.CreateCoreWebView2ControllerOptions();
                    controllerOptions.IsInPrivateModeEnabled = true;
                    await view.EnsureCoreWebView2Async(env, controllerOptions);
                }
                catch (Exception exInPrivate)
                {
                    // Строгая изоляция: никогда не подменяем приватную вкладку обычным профилем.
                    App.Log("INPRIVATE UNAVAILABLE: " + exInPrivate.Message);
                    tab.IsClosed = true;
                    try { _tabs.Remove(tab); } catch { }
                    try { DetachTabVisual(tab); } catch { }
                    try { OnTabClosedForGroups(tab); } catch { }
                    try { DisposeTabView(view); } catch { }
                    try { RefreshTabStripOrder(); } catch { }
                    if (ReferenceEquals(_activeTab, tab)) _activeTab = null;
                    var fallback = _tabs.FirstOrDefault(t => !t.IsClosed);
                    if (fallback != null)
                    {
                        SetActiveTab(fallback, false);
                        ShowPageToast(fallback, "Приватный режим недоступен");
                    }
                    else if (!_switchingWorkspace && !_isClosing)
                    {
                        var nt = await CreateTabAsync(NewTabUrl(), activate: true);
                        if (nt != null) ShowPageToast(nt, "Приватный режим недоступен");
                    }
                    UpdateWindowTitle();
                    return false;
                }
            }
            else
            {
                await view.EnsureCoreWebView2Async(env);
            }
        }
        catch (Exception ex)
        {
            tab.InitTask = null;
            if (!tab.IsClosed)
            {
                App.Log("ENSURE WEBVIEW2 ERROR: " + ex);
                tab.Title = "WebView2 недоступен";
                tab.TitleText.Text = tab.Title;
                if (ReferenceEquals(tab, _activeTab))
                    ShowFatal("Не удалось создать WebView2 для вкладки.\nПроверьте установленный Microsoft Edge WebView2 Runtime.");
            }
            return false;
        }

        if (tab.IsClosed || _isClosing)
        {
            try { DisposeTabView(view); } catch { }
            return false;
        }

        tab.CoreReady = true;
        try { view.ZoomFactorChanged += (_, _) => SafeWebViewEvent(tab, "ZoomFactorChanged", () => OnTabZoomFactorChanged(tab)); } catch { }
        try
        {
            await ConfigureCoreAsync(tab, view.CoreWebView2);
        }
        catch (Exception ex)
        {
            App.Log("CONFIGURE CORE ERROR: " + ex);
        }
        if (tab.IsClosed || _isClosing) return false;

        var target = string.IsNullOrWhiteSpace(tab.PendingUrl) ? tab.Url : tab.PendingUrl;
        tab.PendingUrl = null;
        if (string.IsNullOrWhiteSpace(target)) target = NewTabUrl();
        NavigateTab(tab, target);

        if (ReferenceEquals(tab, _activeTab))
        {
            UpdateAddressFromTab();
            UpdateNavButtons();
            FocusTabContentSoon(tab);
        }
        return true;
    }
}
