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
    private readonly Dictionary<string, CoreWebView2BrowsingDataKinds> _pendingContainerClears = new(StringComparer.OrdinalIgnoreCase);
    private CoreWebView2BrowsingDataKinds _pendingDefaultClear;

    private string ContainerClearMarkerPath(string id) =>
        Path.Combine(SettingsStore.WebViewDataDir, "containers", SanitizeContainerId(id) + ".clear");

    private string DefaultClearMarkerPath => Path.Combine(SettingsStore.WebViewDataDir, "default.clear");

    /// <summary>Отложенная очистка общего профиля: выполнится до первой навигации новой обычной вкладки.</summary>
    private void MarkDefaultPendingClear(CoreWebView2BrowsingDataKinds kinds)
    {
        if (kinds == 0) return;
        try
        {
            Directory.CreateDirectory(SettingsStore.WebViewDataDir);
            File.WriteAllText(DefaultClearMarkerPath, ((int)kinds).ToString());
        }
        catch (Exception ex)
        {
            App.Log("DEFAULT CLEAR MARK: " + ex.Message);
        }
        _pendingDefaultClear |= kinds;
    }

    private void ClearDefaultClearMarker()
    {
        _pendingDefaultClear = 0;
        try
        {
            if (File.Exists(DefaultClearMarkerPath)) File.Delete(DefaultClearMarkerPath);
        }
        catch { }
    }

    private CoreWebView2BrowsingDataKinds TakePendingDefaultClear()
    {
        var bits = (int)_pendingDefaultClear;
        try
        {
            if (File.Exists(DefaultClearMarkerPath) && int.TryParse(File.ReadAllText(DefaultClearMarkerPath).Trim(), out var raw))
                bits |= raw;
        }
        catch { }
        return (CoreWebView2BrowsingDataKinds)bits;
    }

    /// <summary>Все известные контейнеры: загруженные окружения, пространства, вкладки и папки профилей.</summary>
    private HashSet<string> CollectContainerIds()
    {
        var allIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in _containerEnvs.Keys) allIds.Add(SanitizeContainerId(id));
        foreach (var ws in _workspaces)
        {
            var id = SanitizeContainerId(ws.ContainerId);
            if (id.Length > 0) allIds.Add(id);
        }
        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || t.IsPrivate) continue;
            var id = SanitizeContainerId(t.ContainerId);
            if (id.Length > 0) allIds.Add(id);
        }
        try
        {
            var containersDir = Path.Combine(SettingsStore.WebViewDataDir, "containers");
            if (Directory.Exists(containersDir))
            {
                foreach (var dir in Directory.GetDirectories(containersDir))
                {
                    var id = SanitizeContainerId(Path.GetFileName(dir));
                    if (id.Length > 0) allIds.Add(id);
                }
            }
        }
        catch { }
        allIds.Remove("");
        return allIds;
    }

    private void MarkAllContainersPending(CoreWebView2BrowsingDataKinds kinds)
    {
        if (kinds == 0) return;
        foreach (var id in CollectContainerIds()) MarkContainerPendingClear(id, kinds);
    }

    /// <summary>Открытые не-приватные профили (по одному CoreWebView2 на контейнер; пустой id — общий профиль).</summary>
    private List<(string ContainerId, CoreWebView2 Core)> CollectReadyProfiles()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<(string ContainerId, CoreWebView2 Core)>();
        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || t.IsPrivate || !t.CoreReady) continue;
            var id = SanitizeContainerId(t.ContainerId);
            if (!seen.Add(id)) continue;
            try { list.Add((id, t.Core)); } catch { }
        }
        return list;
    }

    private CoreWebView2? FindReadyDefaultCore()
    {
        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || t.IsPrivate || !t.CoreReady) continue;
            if (SanitizeContainerId(t.ContainerId).Length != 0) continue;
            try { return t.Core; } catch { }
        }
        return null;
    }

    /// <summary>Запоминает отложенную очистку контейнера: она выполнится перед первой навигацией новой вкладки в нём.</summary>
    private void MarkContainerPendingClear(string id, CoreWebView2BrowsingDataKinds kinds)
    {
        id = SanitizeContainerId(id);
        if (id.Length == 0 || kinds == 0) return;
        try
        {
            var path = ContainerClearMarkerPath(id);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, ((int)kinds).ToString());
        }
        catch (Exception ex)
        {
            App.Log("CONTAINER CLEAR MARK: " + ex.Message);
        }
        _pendingContainerClears[id] = kinds;
    }

    private void ClearContainerClearMarker(string id)
    {
        id = SanitizeContainerId(id);
        if (id.Length == 0) return;
        _pendingContainerClears.Remove(id);
        try
        {
            var path = ContainerClearMarkerPath(id);
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }

    private CoreWebView2BrowsingDataKinds TakePendingContainerClear(string id)
    {
        id = SanitizeContainerId(id);
        if (id.Length == 0) return 0;
        var bits = 0;
        if (_pendingContainerClears.TryGetValue(id, out var mem)) bits |= (int)mem;
        try
        {
            var path = ContainerClearMarkerPath(id);
            if (File.Exists(path) && int.TryParse(File.ReadAllText(path).Trim(), out var raw))
                bits |= raw;
        }
        catch { }
        return (CoreWebView2BrowsingDataKinds)bits;
    }

    /// <summary>
    /// Очищает данные в изолированных профилях пространств. Открытые вкладки контейнеров
    /// чистятся сразу через их CoreWebView2.Profile; для остальных контейнеров (и загруженных
    /// окружений без вкладок) ставится маркер — очистка произойдёт до первой навигации.
    /// </summary>
    private async Task<int> ClearContainerProfilesAsync(CoreWebView2BrowsingDataKinds kinds)
    {
        if (kinds == 0) return 0;
        // Сначала помечаем все известные контейнеры: даже если приложение закроется
        // или очистка открытой вкладки не успеет, маркер добьёт очистку до первой навигации.
        MarkAllContainersPending(kinds);

        var handled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cleared = 0;
        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || t.IsPrivate || !t.CoreReady) continue;
            var id = SanitizeContainerId(t.ContainerId);
            if (id.Length == 0 || !handled.Add(id)) continue;
            try
            {
                await t.Core.Profile.ClearBrowsingDataAsync(kinds);
                ClearContainerClearMarker(id);
                cleared++;
                App.Log("CLEAR CONTAINER data id=" + id);
            }
            catch (Exception ex)
            {
                App.Log("CLEAR CONTAINER ERROR id=" + id + ": " + ex.Message);
            }
        }
        App.Log("CLEAR CONTAINERS immediate=" + cleared + " pending=" + _pendingContainerClears.Count);
        return cleared;
    }

    /// <summary>
    /// Очистка данных во всех профилях: общий профиль (сразу или отложенным маркером)
    /// и все изолированные контейнеры. Возвращает ok=false, если общий профиль не удалось очистить сразу.
    /// </summary>
    private async Task<(bool ok, string error)> ClearAllProfilesAsync(CoreWebView2BrowsingDataKinds kinds)
    {
        if (kinds == 0) return (true, "");
        // Маркеры ставим до любых ожиданий: даже при таймауте/закрытии очистка добьётся при следующем запуске.
        MarkDefaultPendingClear(kinds);
        MarkAllContainersPending(kinds);

        var ok = true;
        var error = "";
        var defaultCore = FindReadyDefaultCore();
        if (defaultCore != null)
        {
            try
            {
                await defaultCore.Profile.ClearBrowsingDataAsync(kinds);
                ClearDefaultClearMarker();
                App.Log("CLEAR DEFAULT data ok=1");
            }
            catch (Exception ex)
            {
                ok = false;
                error = ex.Message;
                App.Log("CLEAR DEFAULT data error: " + ex.Message);
            }
        }
        else
        {
            App.Log("CLEAR DEFAULT data pending (нет открытой вкладки общего профиля)");
        }
        try
        {
            await ClearContainerProfilesAsync(kinds);
        }
        catch (Exception ex)
        {
            ok = false;
            if (error.Length == 0) error = ex.Message;
            App.Log("CLEAR CONTAINERS error: " + ex.Message);
        }
        return (ok, error);
    }

    /// <summary>
    /// Очистка данных одного контейнера (кнопка в попапе рабочих пространств).
    /// 1 — очищено сразу через открытую вкладку, 0 — отложено до первой навигации, -1 — ошибка.
    /// </summary>
    private async Task<int> ClearSingleContainerAsync(string containerId, CoreWebView2BrowsingDataKinds kinds)
    {
        var id = SanitizeContainerId(containerId);
        if (id.Length == 0 || kinds == 0) return -1;
        MarkContainerPendingClear(id, kinds);
        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || t.IsPrivate || !t.CoreReady) continue;
            if (!string.Equals(SanitizeContainerId(t.ContainerId), id, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                await t.Core.Profile.ClearBrowsingDataAsync(kinds);
                ClearContainerClearMarker(id);
                App.Log("CLEAR CONTAINER data id=" + id);
                return 1;
            }
            catch (Exception ex)
            {
                App.Log("CLEAR CONTAINER ERROR id=" + id + ": " + ex.Message);
                return -1;
            }
        }
        App.Log("CLEAR CONTAINER pending id=" + id);
        return 0;
    }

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

        if (!tab.IsPrivate)
        {
            var containerId = SanitizeContainerId(tab.ContainerId);
            if (containerId.Length > 0)
            {
                var pendingClear = TakePendingContainerClear(containerId);
                if (pendingClear != 0)
                {
                    try
                    {
                        await tab.Core.Profile.ClearBrowsingDataAsync(pendingClear);
                        App.Log("CONTAINER CLEAR before navigate id=" + containerId);
                    }
                    catch (Exception ex)
                    {
                        App.Log("CONTAINER CLEAR ERROR id=" + containerId + ": " + ex.Message);
                    }
                    ClearContainerClearMarker(containerId);
                }
            }
            else
            {
                var pendingDefault = TakePendingDefaultClear();
                if (pendingDefault != 0)
                {
                    try
                    {
                        await tab.Core.Profile.ClearBrowsingDataAsync(pendingDefault);
                        App.Log("DEFAULT CLEAR before navigate ok=1");
                    }
                    catch (Exception ex)
                    {
                        App.Log("DEFAULT CLEAR ERROR: " + ex.Message);
                    }
                    ClearDefaultClearMarker();
                }
            }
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
