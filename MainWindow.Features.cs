using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Astra.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace Astra;

/// <summary>
/// Ядро девяти новых функций ASTRA (Орбита, Комета, Чёрная дыра, Капсула времени,
/// «Где я остановился», Режим миссии, Радар изменений, Звёздная карта, Созвездия).
/// Каждая функция выключается в настройках и хранит данные в отдельном каталоге features/,
/// не меняя старые форматы. Здесь — общие выключатели, хуки, всплывающие карточки и уведомления.
/// </summary>
public partial class MainWindow
{
    private FeatureFlags _featureFlags = new();
    private bool _featuresReady;
    private readonly HashSet<Guid> _ephemeralFeatureTabs = new();
    private readonly HashSet<Guid> _suppressRememberTabs = new();
    private readonly Dictionary<Guid, long> _tabRecency = new();
    private readonly Dictionary<Guid, FeatureFlags> _tabPageScripts = new();
    private readonly Dictionary<Guid, FeaturePageSession> _tabPageSessions = new();
    private long _recencyTick;

    private sealed class FeaturePageSession
    {
        public string Token { get; init; } = "";
        public string Inbox { get; init; } = "";
    }

    private FeaturePageSession EnsureFeaturePageSession(BrowserTab tab)
    {
        if (_tabPageSessions.TryGetValue(tab.Id, out var session)) return session;
        session = new FeaturePageSession
        {
            Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(),
            Inbox = "__astraFeatInbox_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant()
        };
        _tabPageSessions[tab.Id] = session;
        return session;
    }

    private Grid? _featureSheetHost;
    private Border? _featureSheetPanel;
    private StackPanel? _featureSheetBody;
    private Action? _featureSheetOnClosed;
    private FeatureToastWindow? _featureToast;
    private Popup? _featureMenuPopup;
    private PowerModeChangedEventHandler? _featurePowerHandler;

    private sealed class FeatureMenuItem
    {
        public string Glyph = "";
        public string Text = "";
        public string Hint = "";
        public Action? Action = null;
        public bool Enabled = true;
        public bool Danger = false;
    }

    private void InitFeatures()
    {
        try
        {
            _featureFlags = FeatureStore.LoadFlags();
            _recencyTick = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }
        catch (Exception ex)
        {
            App.Log("FEATURES INIT FLAGS: " + ex.Message);
            _featureFlags = new FeatureFlags();
        }
        _downloads.MultiPartDownloadsEnabled = _featureFlags.MultiPartDownloads;
        TryFeatureInit("Orbit", InitOrbitFeature);
        TryFeatureInit("Comet", InitCometFeature);
        TryFeatureInit("BlackHole", InitBlackHoleFeature);
        TryFeatureInit("TimeCapsule", InitTimeCapsuleFeature);
        TryFeatureInit("Reading", InitReadingFeature);
        TryFeatureInit("Mission", InitMissionFeature);
        TryFeatureInit("Radar", InitRadarFeature);
        TryFeatureInit("Constellations", InitConstellationsFeature);
        TryFeatureInit("Eraser", InitEraserFeature);
        TryFeatureInit("Sticker", InitStickerFeature);
        TryFeatureInit("TimeMachine", InitTimeMachineFeature);
        try
        {
            _featurePowerHandler = (_, e) =>
            {
                if (e.Mode != PowerModes.Resume) return;
                try { OnFeaturePowerResume(); } catch (Exception ex) { App.Log("FEATURES RESUME: " + ex.Message); }
            };
            SystemEvents.PowerModeChanged += _featurePowerHandler;
        }
        catch { }
        _featuresReady = true;
        ApplyFeatureFlagsUi();
        // Доступность и автоматизация: UIA SelectionItemPattern.Select() у RadioButton выставляет
        // IsChecked, но не вызывает Click. Досинхронизируем раздел меню по событию Checked
        // (для обычного клика результат тот же: MenuTab_Click выставляет тот же раздел).
        try
        {
            var menuTabs = new (RadioButton? rb, string id)[]
            {
                (MenuTabMain, "main"), (MenuTabTabs, "tabs"), (MenuTabRead, "read"),
                (MenuTabView, "view"), (MenuTabTools, "tools"), (MenuTabData, "data")
            };
            foreach (var (rb, id) in menuTabs)
            {
                if (rb == null) continue;
                var tabId = id;
                rb.Checked += (_, _) =>
                {
                    if (_menuTab == tabId) return;
                    _menuTab = tabId;
                    try { ApplyMenuTab(); } catch { }
                };
            }
        }
        catch { }
    }

    private void TryFeatureInit(string name, Action init)
    {
        try { init(); }
        catch (Exception ex) { App.Log("FEATURES INIT " + name + ": " + ex.Message); }
    }

    private void OnFeaturePowerResume()
    {
        OnFeaturePowerResumeComet();
        OnFeaturePowerResumeCapsule();
        OnFeaturePowerResumeMission();
        OnFeaturePowerResumeRadar();
    }

    // ───────────────────────────── хуки из основного кода ─────────────────────────────

    /// <summary>Только страничные функции (то, что выполняется в документе сайта).</summary>
    private static FeatureFlags PageScriptFlags(FeatureFlags f) => new()
    {
        Orbit = f.Orbit,
        Comet = f.Comet,
        ContinueReading = f.ContinueReading,
        MissionMode = f.MissionMode,
        ChangeRadar = f.ChangeRadar,
        Peek = f.Peek,
        Eraser = f.Eraser,
        Sticker = f.Sticker,
        BlackHole = false,
        TimeCapsule = false,
        TimeMachine = false,
        StarMap = false,
        Constellations = false,
        MultiPartDownloads = false
    };

    private async Task ConfigureFeatureCoreAsync(BrowserTab tab, CoreWebView2 core)
    {
        if (!_featuresReady) return;
        var scriptFlags = PageScriptFlags(_featureFlags);
        if (!scriptFlags.AnyPageScript) return;
        try
        {
            var session = EnsureFeaturePageSession(tab);
            var script = FeatureScripts.Build(scriptFlags, session.Token, session.Inbox);
            if (script.Length == 0) return;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(script);
            _tabPageScripts[tab.Id] = scriptFlags;
        }
        catch (Exception ex)
        {
            App.Log("FEATURES CORE SCRIPT: " + ex.Message);
        }
    }

    /// <summary>Сообщает странице текущие выключатели (после навигации и после featuresOff).</summary>
    private void SendPageFlags(BrowserTab? tab)
    {
        if (tab == null || tab.IsClosed || !tab.CoreReady || !IsFeatureTabWeb(tab)) return;
        SendFeatureMessage(tab, new
        {
            __astraFeat = true,
            type = "pageFlags",
            flags = new
            {
                orbit = _featureFlags.Orbit,
                comet = _featureFlags.Comet,
                continueReading = _featureFlags.ContinueReading,
                missionMode = _featureFlags.MissionMode,
                changeRadar = _featureFlags.ChangeRadar,
                peek = _featureFlags.Peek,
                eraser = _featureFlags.Eraser,
                sticker = _featureFlags.Sticker
            }
        });
    }

    /// <summary>
    /// Включает страничные функции, которых не было в скрипте вкладки на момент её создания:
    /// досылает скрипт только с недостающими функциями (без дублей и без перезагрузки страницы).
    /// </summary>
    private async Task UpgradePageScriptsAsync()
    {
        if (!_featuresReady) return;
        var current = PageScriptFlags(_featureFlags);
        if (!current.AnyPageScript) return;
        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || !t.CoreReady) continue;
            if (!_tabPageScripts.TryGetValue(t.Id, out var installed))
                installed = new FeatureFlags { Orbit = false, Comet = false, ContinueReading = false, MissionMode = false, ChangeRadar = false, Peek = false, Eraser = false, Sticker = false, TimeMachine = false };
            var missing = new FeatureFlags
            {
                Orbit = current.Orbit && !installed.Orbit,
                Comet = current.Comet && !installed.Comet,
                ContinueReading = current.ContinueReading && !installed.ContinueReading,
                MissionMode = current.MissionMode && !installed.MissionMode,
                ChangeRadar = current.ChangeRadar && !installed.ChangeRadar,
                Peek = current.Peek && !installed.Peek,
                Eraser = current.Eraser && !installed.Eraser,
                Sticker = current.Sticker && !installed.Sticker,
                BlackHole = false, TimeCapsule = false, TimeMachine = false, StarMap = false, Constellations = false, MultiPartDownloads = false
            };
            if (!missing.AnyPageScript) continue;
            var session = EnsureFeaturePageSession(t);
            var script = FeatureScripts.Build(missing, session.Token, session.Inbox);
            if (script.Length == 0) continue;
            try
            {
                await t.Core.AddScriptToExecuteOnDocumentCreatedAsync(script);
                if (!t.IsClosed && t.CoreReady && IsFeatureTabWeb(t)) await t.Core.ExecuteScriptAsync(script);
                _tabPageScripts[t.Id] = new FeatureFlags
                {
                    Orbit = installed.Orbit || missing.Orbit,
                    Comet = installed.Comet || missing.Comet,
                    ContinueReading = installed.ContinueReading || missing.ContinueReading,
                    MissionMode = installed.MissionMode || missing.MissionMode,
                    ChangeRadar = installed.ChangeRadar || missing.ChangeRadar,
                    Peek = installed.Peek || missing.Peek,
                    Eraser = installed.Eraser || missing.Eraser,
                    Sticker = installed.Sticker || missing.Sticker,
                    BlackHole = false, TimeCapsule = false, TimeMachine = false, StarMap = false, Constellations = false, MultiPartDownloads = false
                };
            }
            catch (Exception ex)
            {
                App.Log("FEATURES UPGRADE SCRIPT: " + ex.Message);
            }
        }
    }

    private void OnLoadedFeatures()
    {
        if (!_featuresReady) return;
        try { OnLoadedTimeCapsule(); } catch (Exception ex) { App.Log("FEATURES LOADED CAPSULE: " + ex.Message); }
        try { OnLoadedMission(); } catch (Exception ex) { App.Log("FEATURES LOADED MISSION: " + ex.Message); }
        try { OnLoadedRadar(); } catch (Exception ex) { App.Log("FEATURES LOADED RADAR: " + ex.Message); }
        try { _ = PushFeatureFlagsToNewTabsAsync(); } catch { }
    }

    private void OnNavigationCompletedFeatures(BrowserTab tab, bool success)
    {
        if (!_featuresReady) return;
        try { SendPageFlags(tab); } catch { }
        try { OnNavigationCompletedComet(tab, success); } catch (Exception ex) { App.Log("FEATURES NAV COMET: " + ex.Message); }
        try { OnNavigationCompletedReading(tab, success); } catch (Exception ex) { App.Log("FEATURES NAV READING: " + ex.Message); }
        try { OnNavigationCompletedMission(tab, success); } catch (Exception ex) { App.Log("FEATURES NAV MISSION: " + ex.Message); }
        try { OnNavigationCompletedRadar(tab, success); } catch (Exception ex) { App.Log("FEATURES NAV RADAR: " + ex.Message); }
        try { _ = SyncEraserRulesToTabAsync(tab); } catch { }
        try { _ = SyncStickerToTabAsync(tab); } catch { }
        try { OnNavigationCompletedTimeMachine(tab, success); } catch (Exception ex) { App.Log("FEATURES NAV TIMEMACHINE: " + ex.Message); }
    }

    private void OnHistoryChangedFeatures(BrowserTab tab)
    {
        if (!_featuresReady) return;
        try { OnHistoryChangedMission(tab); } catch { }
        try { _ = OnHistoryChangedReadingAsync(tab); } catch { }
        try { _ = SyncStickerToTabAsync(tab); } catch { }
        try { OnHistoryChangedTimeMachine(tab); } catch { }
    }

    private void OnActiveTabChangedFeatures(BrowserTab? prev, BrowserTab tab)
    {
        if (!_featuresReady) return;
        _recencyTick++;
        _tabRecency[tab.Id] = _recencyTick;
        try { OnActiveTabChangedOrbit(prev, tab); } catch { }
        try { OnActiveTabChangedComet(prev, tab); } catch { }
        try { OnActiveTabChangedMission(prev, tab); } catch { }
    }

    private bool IsEphemeralFeatureTab(BrowserTab tab)
    {
        return _ephemeralFeatureTabs.Contains(tab.Id) || _suppressRememberTabs.Contains(tab.Id);
    }

    private void OnTabClosingFeatures(BrowserTab tab)
    {
        _ephemeralFeatureTabs.Remove(tab.Id);
        _suppressRememberTabs.Remove(tab.Id);
        _tabPageScripts.Remove(tab.Id);
        _tabPageSessions.Remove(tab.Id);
        _tabRecency.Remove(tab.Id);
        try { OnTabClosedTimeMachine(tab); } catch { }
        try { OnTabClosedOrbit(tab); } catch { }
        try { OnTabClosedComet(tab); } catch { }
        try { OnTabClosedConstellations(tab); } catch { }
        try { OnTabClosedRadar(tab); } catch { }
        try { if (ReferenceEquals(tab, _peekSourceTab)) ClosePeek(); } catch { }
    }

    private void CleanupFeatures()
    {
        if (!_featuresReady) return;
        _featuresReady = false;
        try { if (_featurePowerHandler != null) SystemEvents.PowerModeChanged -= _featurePowerHandler; } catch { }
        _featurePowerHandler = null;
        try { StopCometTimers(); } catch { }
        try { StopCapsuleTimer(); } catch { }
        try { StopMissionTimer(); } catch { }
        try { StopRadarFeature(); } catch { }
        try { CloseFeatureSheet(); } catch { }
        try { ClosePeek(); } catch { }
        try { CloseFeatureMenu(); } catch { }
        try { _featureToast?.Close(); } catch { }
        _featureToast = null;
        try { FeatureStore.FlushAll(); } catch { }
    }

    // ───────────────────────────── сообщения со страниц ─────────────────────────────

    private bool HandleFeatureWebMessage(BrowserTab tab, JsonElement root)
    {
        if (tab.IsClosed || string.IsNullOrWhiteSpace(tab.Url)) return true;
        var type = root.TryGetProperty("type", out var tEl) && tEl.ValueKind == JsonValueKind.String ? tEl.GetString() ?? "" : "";
        if (type.Length == 0) return true;
        // Сообщения принимаются только от нашего же страничного скрипта: он один знает
        // секрет вкладки (замыкание до скриптов сайта). Сайт не может подделать команды.
        if (!_tabPageSessions.TryGetValue(tab.Id, out var pageSession)) return true;
        var token = root.TryGetProperty("tok", out var tokEl) && tokEl.ValueKind == JsonValueKind.String ? tokEl.GetString() ?? "" : "";
        if (!string.Equals(token, pageSession.Token, StringComparison.Ordinal)) return true;
        try
        {
            switch (type)
            {
                case "orbitShow":
                case "orbitPick":
                    if (_featureFlags.Orbit) HandleOrbitMessage(tab, type, root);
                    break;
                case "cometActivity":
                case "cometKeep":
                    if (_featureFlags.Comet) HandleCometMessage(tab, type, root);
                    break;
                case "readingPos":
                case "readingContinued":
                    if (_featureFlags.ContinueReading) HandleReadingMessage(tab, type, root);
                    break;
                case "radarPicked":
                case "radarPickCancel":
                    if (_featureFlags.ChangeRadar) HandleRadarMessage(tab, type, root);
                    break;
                case "peekOpen":
                    if (_featureFlags.Peek) HandlePeekMessage(tab, root);
                    break;
                case "eraserHide":
                    if (_featureFlags.Eraser) HandleEraserHide(tab, root);
                    break;
                case "eraserUndo":
                    if (_featureFlags.Eraser) HandleEraserUndo(tab, root);
                    break;
                case "stickerSave":
                    if (_featureFlags.Sticker) HandleStickerSave(tab, root);
                    break;
            }
        }
        catch (Exception ex)
        {
            App.Log("FEATURES MESSAGE " + type + ": " + ex.Message);
        }
        return true;
    }

    /// <summary>Отправляет объект-сообщение в страницу (используется новыми функциями).</summary>
    private void SendFeatureMessage(BrowserTab? tab, object payload)
    {
        if (tab == null || tab.IsClosed || !tab.CoreReady) return;
        try
        {
            var json = JsonSerializer.Serialize(payload);
            // Доставка через скрытый ящик страничного скрипта: сайт не может прослушать сообщения
            // (цель миссии, вкладки Орбиты) через chrome.webview.addEventListener.
            if (_tabPageSessions.TryGetValue(tab.Id, out var session))
            {
                _ = DeliverFeatureMessageAsync(tab, session, json);
                return;
            }
            tab.Core.PostWebMessageAsJson(json);
        }
        catch (Exception ex)
        {
            App.Log("FEATURES POST: " + ex.Message);
        }
    }

    private static async Task DeliverFeatureMessageAsync(BrowserTab tab, FeaturePageSession session, string json)
    {
        try
        {
            if (tab.IsClosed || !tab.CoreReady) return;
            var inbox = JsonSerializer.Serialize(session.Inbox);
            var token = JsonSerializer.Serialize(session.Token);
            await tab.Core.ExecuteScriptAsync("window[" + inbox + "] && window[" + inbox + "].deliver(" + token + ", " + json + ")");
        }
        catch { }
    }

    private async Task ExecuteFeatureScriptAsync(BrowserTab? tab, string script)
    {
        if (tab == null || tab.IsClosed || !tab.CoreReady) return;
        try { await tab.Core.ExecuteScriptAsync(script); } catch { }
    }

    // ───────────────────────────── выключатели функций ─────────────────────────────

    private void HandleFeatureSettingsMessage(JsonElement root)
    {
        if (!root.TryGetProperty("features", out var f) || f.ValueKind != JsonValueKind.Object) return;
        var old = _featureFlags.Clone();
        bool Read(string name, bool cur, out bool value)
        {
            value = cur;
            if (!f.TryGetProperty(name, out var el) || (el.ValueKind != JsonValueKind.True && el.ValueKind != JsonValueKind.False)) return false;
            value = el.GetBoolean();
            return value != cur;
        }
        if (Read("orbit", _featureFlags.Orbit, out var vOrbit)) _featureFlags.Orbit = vOrbit;
        if (Read("comet", _featureFlags.Comet, out var vComet)) _featureFlags.Comet = vComet;
        if (Read("blackHole", _featureFlags.BlackHole, out var vBlackHole)) _featureFlags.BlackHole = vBlackHole;
        if (Read("timeCapsule", _featureFlags.TimeCapsule, out var vCapsule)) _featureFlags.TimeCapsule = vCapsule;
        if (Read("continueReading", _featureFlags.ContinueReading, out var vReading)) _featureFlags.ContinueReading = vReading;
        if (Read("missionMode", _featureFlags.MissionMode, out var vMission)) _featureFlags.MissionMode = vMission;
        if (Read("changeRadar", _featureFlags.ChangeRadar, out var vRadar)) _featureFlags.ChangeRadar = vRadar;
        if (Read("starMap", _featureFlags.StarMap, out var vStarMap)) _featureFlags.StarMap = vStarMap;
        if (Read("constellations", _featureFlags.Constellations, out var vConst)) _featureFlags.Constellations = vConst;
        if (Read("multiPartDownloads", _featureFlags.MultiPartDownloads, out var vDl)) _featureFlags.MultiPartDownloads = vDl;
        if (Read("peek", _featureFlags.Peek, out var vPeek)) _featureFlags.Peek = vPeek;
        if (Read("eraser", _featureFlags.Eraser, out var vEraser)) _featureFlags.Eraser = vEraser;
        if (Read("sticker", _featureFlags.Sticker, out var vSticker)) _featureFlags.Sticker = vSticker;
        if (Read("timeMachine", _featureFlags.TimeMachine, out var vTimeMachine)) _featureFlags.TimeMachine = vTimeMachine;
        if (JsonSerializer.Serialize(old) == JsonSerializer.Serialize(_featureFlags)) return;
        FeatureStore.SaveNow("features", _featureFlags);
        ApplyFeatureFlagsChange(old);
    }

    private void ApplyFeatureFlagsChange(FeatureFlags old)
    {
        _downloads.MultiPartDownloadsEnabled = _featureFlags.MultiPartDownloads;
        ApplyFeatureFlagsUi();
        _ = PushFeatureFlagsToNewTabsAsync();
        var pageTurnedOn = (_featureFlags.Orbit && !old.Orbit) || (_featureFlags.Comet && !old.Comet) ||
                           (_featureFlags.ContinueReading && !old.ContinueReading) || (_featureFlags.MissionMode && !old.MissionMode) ||
                           (_featureFlags.ChangeRadar && !old.ChangeRadar) || (_featureFlags.Peek && !old.Peek) ||
                           (_featureFlags.Eraser && !old.Eraser) || (_featureFlags.Sticker && !old.Sticker);
        var pageChanged = old.Orbit != _featureFlags.Orbit || old.Comet != _featureFlags.Comet ||
                          old.ContinueReading != _featureFlags.ContinueReading || old.MissionMode != _featureFlags.MissionMode ||
                          old.ChangeRadar != _featureFlags.ChangeRadar || old.Peek != _featureFlags.Peek ||
                          old.Eraser != _featureFlags.Eraser || old.Sticker != _featureFlags.Sticker;
        if (!_featureFlags.Peek) { try { ClosePeek(); } catch { } }
        if (pageTurnedOn) _ = UpgradePageScriptsThenRefreshAsync(); else if (pageChanged) _ = RefreshAllFeaturePagesAsync();
        try { OnFeatureFlagsChangedConstellations(); } catch { }
        if (!_featureFlags.Orbit) { try { ResetOrbitSession(); } catch { } }
        if (!_featureFlags.Comet) CloseAllCometBanners();
        if (!_featureFlags.TimeCapsule) { try { StopCapsuleTimer(); } catch { } }
        else if (!old.TimeCapsule) { try { ScheduleCapsuleTimer(); } catch { } }
        if (!_featureFlags.MissionMode) { try { StopMissionTimer(); } catch { } }
        else if (!old.MissionMode) { try { ResumeMissionFromStore(); } catch { } }
        if (!_featureFlags.ChangeRadar) { try { StopRadarFeature(); } catch { } }
        else if (!old.ChangeRadar) { try { InitRadarFeature(); } catch { } }
        if (!_featureFlags.TimeMachine) { try { CancelTimeMachinePending(); } catch { } }
    }

    private void ApplyFeatureFlagsUi()
    {
        try { UpdateFeatureMenuHints(); } catch { }
        try { if (!_featureFlags.MissionMode) MissionPill.Visibility = Visibility.Collapsed; else UpdateMissionPill(); } catch { }
    }

    private void BroadcastFeaturesOff()
    {
        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || !t.CoreReady) continue;
            SendFeatureMessage(t, new { __astraFeat = true, type = "featuresOff" });
        }
    }

    private async Task UpgradePageScriptsThenRefreshAsync()
    {
        try { await UpgradePageScriptsAsync(); } catch { }
        await RefreshAllFeaturePagesAsync();
    }

    private async Task RefreshAllFeaturePagesAsync()
    {
        // Сначала гасим оверлеи на всех вкладках, затем возвращаем состояние всё ещё включённых функций.
        BroadcastFeaturesOff();
        await Task.Delay(40);
        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || !t.CoreReady) continue;
            try { SendPageFlags(t); } catch { }
            try { await RefreshFeatureStateForTabAsync(t); } catch { }
        }
    }

    private async Task RefreshFeatureStateForTabAsync(BrowserTab tab)
    {
        if (tab.IsClosed || !tab.CoreReady) return;
        try { if (_cometTabs.ContainsKey(tab.Id)) SendCometState(tab); } catch { }
        try { await RefreshMissionForTabAsync(tab); } catch { }
        try { await SendReadingStateForTabAsync(tab); } catch { }
        try { await SyncEraserRulesToTabAsync(tab); } catch { }
        try { await SyncStickerToTabAsync(tab); } catch { }
    }

    private async Task PushFeatureFlagsToNewTabsAsync()
    {
        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || !t.CoreReady) continue;
            if (t.IsNewTab || t.IsInternal) await PushFeatureFlagsAsync(t);
        }
    }

    private async Task PushFeatureFlagsAsync(BrowserTab tab)
    {
        if (tab.IsClosed || !tab.CoreReady) return;
        try
        {
            var json = JsonSerializer.Serialize(_featureFlags, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            await tab.Core.ExecuteScriptAsync("window.__astraFeatureFlags && window.__astraFeatureFlags(" + json + ");");
        }
        catch { }
    }

    private bool IsFeatureTabWeb(BrowserTab? tab)
    {
        return tab != null && !tab.IsClosed && tab.CoreReady && !tab.IsNewTab && !tab.IsInternal &&
               (tab.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || tab.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
    }

    // ───────────────────────────── уведомления и карточки ─────────────────────────────

    private void ShowFeatureToast(string title, string message, Action? onClick = null, int seconds = 7)
    {
        try
        {
            if (_isClosing) return;
            if (QaOffscreen)
            {
                App.Log("FEATURE TOAST: " + title + " — " + message);
                return;
            }
            try { _featureToast?.Close(); } catch { }
            var toast = new FeatureToastWindow(title, message, onClick, seconds);
            _featureToast = toast;
            toast.Closed += (_, _) => { if (ReferenceEquals(_featureToast, toast)) _featureToast = null; };
            toast.Show();
        }
        catch (Exception ex)
        {
            App.Log("FEATURE TOAST: " + ex.Message);
        }
    }

    private static Color BrushColor(Brush? b, Color fallback)
    {
        return b is SolidColorBrush s ? s.Color : fallback;
    }

    private void CloseFeatureSheet()
    {
        var host = _featureSheetHost;
        _featureSheetHost = null;
        _featureSheetPanel = null;
        _featureSheetBody = null;
        var cb = _featureSheetOnClosed;
        _featureSheetOnClosed = null;
        if (host != null)
        {
            try { RootGrid.Children.Remove(host); } catch { }
        }
        try { cb?.Invoke(); } catch (Exception ex) { App.Log("FEATURE SHEET CLOSE: " + ex.Message); }
    }

    /// <summary>Открывает карточку-лист поверх окна в стиле ASTRA. Возвращает StackPanel для содержимого.</summary>
    private StackPanel OpenFeatureSheet(string title, string subtitle, double width, double maxHeight, Action? onClosed = null)
    {
        CloseFeatureSheet();
        var host = new Grid
        {
            Background = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0)),
            Focusable = true
        };
        Grid.SetColumnSpan(host, 3);
        Panel.SetZIndex(host, 1500);
        host.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            CloseFeatureSheet();
        };
        host.MouseLeftButtonDown += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, host)) CloseFeatureSheet();
        };

        var panel = new Border
        {
            Width = width,
            MaxHeight = maxHeight,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(18, 15, 18, 15),
            Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 4, Direction = 270, Opacity = 0.35, Color = Colors.Black }
        };
        panel.SetResourceReference(Border.BackgroundProperty, "PanelBg");
        panel.SetResourceReference(Border.BorderBrushProperty, "ChromeBorder");
        var rootStack = new StackPanel();
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel();
        var titleTb = new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        titleTb.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        titles.Children.Add(titleTb);
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            var subTb = new TextBlock { Text = subtitle, FontSize = 11.5, Margin = new Thickness(0, 3, 12, 0), TextWrapping = TextWrapping.Wrap };
            subTb.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            titles.Children.Add(subTb);
        }
        head.Children.Add(titles);
        var closeBtn = new Button
        {
            Content = "×",
            Width = 28,
            Height = 28,
            FontSize = 16,
            Style = TryFindResource("IconButtonStyle") as Style,
            ToolTip = "Закрыть (Esc)"
        };
        closeBtn.SetResourceReference(Control.ForegroundProperty, "MutedBrush");
        System.Windows.Automation.AutomationProperties.SetAutomationId(closeBtn, "FeatureSheetClose");
        closeBtn.Click += (_, _) => CloseFeatureSheet();
        Grid.SetColumn(closeBtn, 1);
        head.Children.Add(closeBtn);
        rootStack.Children.Add(head);

        var divider = new Border { Height = 1, Margin = new Thickness(0, 11, 0, 12) };
        divider.SetResourceReference(Border.BackgroundProperty, "ChromeBorder");
        rootStack.Children.Add(divider);

        var body = new StackPanel();
        var scroll = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            MaxHeight = Math.Max(120, maxHeight - 128)
        };
        rootStack.Children.Add(scroll);
        panel.Child = rootStack;
        host.Children.Add(panel);
        RootGrid.Children.Add(host);

        _featureSheetHost = host;
        _featureSheetPanel = panel;
        _featureSheetBody = body;
        _featureSheetOnClosed = onClosed;

        var animate = false;
        try { animate = _settings.Anim && SystemParameters.ClientAreaAnimation && SystemParameters.MenuAnimation; } catch { }
        if (animate)
        {
            panel.Opacity = 0;
            panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });
        }
        try { host.Focus(); } catch { }
        return body;
    }

    private TextBlock MakeSheetText(string text, double size = 12.5, string brushKey = "TextBrush", bool wrap = true, bool bold = false)
    {
        var tb = new TextBlock
        {
            Text = text ?? "",
            FontSize = size,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        return tb;
    }

    private TextBlock MakeLinkText(string text, double size = 10.5)
    {
        var tb = MakeSheetText(text, size, "AccentInkBrush", false);
        return tb;
    }

    private Button MakeSheetButton(string text, bool primary, Action onClick, bool enabled = true)
    {
        var btn = new Button
        {
            Content = text,
            Style = TryFindResource(primary ? "PrimaryButtonStyle" : "PillButtonStyle") as Style,
            Height = 32,
            MinWidth = primary ? 96 : 72,
            Padding = new Thickness(primary ? 14 : 12, 0, primary ? 14 : 12, 0),
            Margin = new Thickness(0, 0, 8, 0),
            FontSize = 12.5,
            IsEnabled = enabled,
            Cursor = enabled ? Cursors.Hand : Cursors.Arrow,
            ToolTip = text
        };
        if (!primary)
        {
            btn.SetResourceReference(Control.BackgroundProperty, "Surface2Brush");
            btn.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        }
        btn.Click += (_, e) =>
        {
            e.Handled = true;
            try { onClick(); }
            catch (Exception ex) { App.Log("FEATURE SHEET CLICK: " + ex.Message); }
        };
        return btn;
    }

    private Button MakeDangerSheetButton(string text, Action onClick, bool enabled = true)
    {
        var btn = MakeSheetButton(text, false, onClick, enabled);
        btn.SetResourceReference(Control.ForegroundProperty, "DangerBrush");
        return btn;
    }

    private Border MakeInputFrame(TextBox box, double height = 34, double marginBottom = 0)
    {
        var frame = new Border
        {
            Height = height,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, marginBottom)
        };
        frame.SetResourceReference(Border.BackgroundProperty, "AddressBgBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "ChromeBorder");
        frame.Child = box;
        return frame;
    }

    private TextBox MakeSheetInput(string placeholder, string value = "", double height = 34, bool multiline = false, double boxHeight = 30)
    {
        var box = new TextBox
        {
            Text = value ?? "",
            Style = TryFindResource("AddressBoxStyle") as Style,
            Height = boxHeight,
            Margin = new Thickness(10, 0, 10, 0),
            FontSize = 13,
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
            VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden,
            Padding = multiline ? new Thickness(0, 6, 0, 6) : new Thickness(0)
        };
        box.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        box.SetResourceReference(TextBoxBase.CaretBrushProperty, "TextBrush");
        box.ToolTip = placeholder;
        return box;
    }

    private Border MakeSheetInputFrame(string placeholder, out TextBox box, double height = 34, bool multiline = false, double marginBottom = 0, double boxHeight = 30)
    {
        box = MakeSheetInput(placeholder, "", height, multiline, boxHeight);
        return MakeInputFrame(box, height, marginBottom);
    }

    private FrameworkElement MakeSheetToggle(string label, string desc, bool value, Action<bool> onChanged)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 7) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var texts = new StackPanel { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(MakeSheetText(label, 12.5, "TextBrush", false));
        if (!string.IsNullOrWhiteSpace(desc))
        {
            var d = MakeSheetText(desc, 10.5, "MutedBrush", true);
            d.Margin = new Thickness(0, 2, 0, 0);
            texts.Children.Add(d);
        }
        grid.Children.Add(texts);
        var cur = value;
        var toggle = new Button
        {
            Width = 58,
            Height = 28,
            Padding = new Thickness(0),
            Cursor = Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = _featuresReady
        };
        void Apply()
        {
            toggle.Content = cur ? "вкл" : "выкл";
            toggle.SetResourceReference(Control.BackgroundProperty, cur ? "AccentBrush" : "Surface2Brush");
            toggle.SetResourceReference(Control.ForegroundProperty, cur ? "AccentButtonTextBrush" : "MutedBrush");
            toggle.ToolTip = (cur ? "Включено" : "Выключено") + ": нажмите, чтобы " + (cur ? "выключить" : "включить");
        }
        Apply();
        toggle.Click += (_, e) =>
        {
            e.Handled = true;
            cur = !cur;
            Apply();
            try { onChanged(cur); } catch (Exception ex) { App.Log("FEATURE TOGGLE: " + ex.Message); }
        };
        Grid.SetColumn(toggle, 1);
        grid.Children.Add(toggle);
        return grid;
    }

    private void ShowFeatureConfirm(string title, string message, string confirmLabel, Action onConfirm, string? cancelLabel = null, string? subtitle = null)
    {
        var body = OpenFeatureSheet(title, subtitle ?? "", 470, 420);
        var tb = MakeSheetText(message, 12.5, "Text2Brush", true);
        tb.Margin = new Thickness(0, 0, 0, 14);
        tb.LineHeight = 18;
        body.Children.Add(tb);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 0) };
        row.Children.Add(MakeSheetButton(cancelLabel ?? "Отмена", false, CloseFeatureSheet));
        row.Children.Add(MakeSheetButton(confirmLabel, true, () =>
        {
            CloseFeatureSheet();
            try { onConfirm(); } catch (Exception ex) { App.Log("FEATURE CONFIRM: " + ex.Message); }
        }));
        body.Children.Add(row);
    }

    // ───────────────────────────── всплывающее меню действий ─────────────────────────────

    private void CloseFeatureMenu()
    {
        if (_featureMenuPopup == null) return;
        try { _featureMenuPopup.IsOpen = false; } catch { }
        try { RootGrid.Children.Remove(_featureMenuPopup); } catch { }
        _featureMenuPopup = null;
    }

    private void ShowFeatureActionMenu(IList<FeatureMenuItem> items)
    {
        if (items == null || items.Count == 0) return;
        CloseFeatureMenu();
        var popup = new Popup
        {
            PlacementTarget = _activeTab?.View ?? (UIElement)RootGrid,
            Placement = PlacementMode.MousePoint,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
            HorizontalOffset = 2,
            VerticalOffset = 2
        };
        var border = new Border
        {
            Width = 264,
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(5),
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Direction = 270, Opacity = 0.22, Color = Colors.Black }
        };
        border.SetResourceReference(Border.BackgroundProperty, "PanelBg");
        border.SetResourceReference(Border.BorderBrushProperty, "ChromeBorder");
        var sp = new StackPanel();
        foreach (var it in items)
        {
            if (it.Text == "-")
            {
                var sep = new Border { Height = 1, Margin = new Thickness(8, 4, 8, 4) };
                sep.SetResourceReference(Border.BackgroundProperty, "ChromeBorder");
                sp.Children.Add(sep);
                continue;
            }
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var glyph = new TextBlock
            {
                Text = it.Glyph,
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            glyph.SetResourceReference(TextBlock.ForegroundProperty, it.Danger ? "DangerBrush" : "AccentInkBrush");
            grid.Children.Add(glyph);
            var text = new TextBlock
            {
                Text = it.Text,
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, it.Danger ? "DangerBrush" : "TextBrush");
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            if (!string.IsNullOrWhiteSpace(it.Hint))
            {
                var hint = new TextBlock
                {
                    Text = it.Hint,
                    FontSize = 10.5,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0),
                    MaxWidth = 96,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                hint.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                Grid.SetColumn(hint, 2);
                grid.Children.Add(hint);
            }
            var btn = new Button
            {
                Style = TryFindResource("MenuItemStyle") as Style,
                Height = 32,
                Content = grid,
                IsEnabled = it.Enabled,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            var act = it.Action;
            btn.Click += (_, e) =>
            {
                e.Handled = true;
                CloseFeatureMenu();
                try { act?.Invoke(); } catch (Exception ex) { App.Log("FEATURE MENU ACTION: " + ex.Message); }
            };
            sp.Children.Add(btn);
        }
        border.Child = sp;
        popup.Child = border;
        _featureMenuPopup = popup;
        popup.Closed += (_, _) =>
        {
            if (ReferenceEquals(_featureMenuPopup, popup))
            {
                try { RootGrid.Children.Remove(popup); } catch { }
                _featureMenuPopup = null;
            }
        };
        RootGrid.Children.Add(popup);
        popup.IsOpen = true;
    }

    // ───────────────────────────── пункты меню ─────────────────────────────

    private void UpdateFeatureMenuHints()
    {
        try { UpdateBlackHoleHint(); } catch { }
        try { UpdateRadarHint(); } catch { }
        try { UpdateMissionHint(); } catch { }
        try { UpdateTimeMachineHint(); } catch { }
        try
        {
            if (FindName("MenuCometBtn") is FrameworkElement cometBtn) cometBtn.Visibility = _featureFlags.Comet ? Visibility.Visible : Visibility.Collapsed;
            if (FindName("MenuBlackHoleBtn") is FrameworkElement bhBtn) bhBtn.Visibility = _featureFlags.BlackHole ? Visibility.Visible : Visibility.Collapsed;
            if (FindName("MenuCapsuleBtn") is FrameworkElement capBtn) capBtn.Visibility = _featureFlags.TimeCapsule ? Visibility.Visible : Visibility.Collapsed;
            if (FindName("MenuMissionBtn") is FrameworkElement misBtn) misBtn.Visibility = _featureFlags.MissionMode ? Visibility.Visible : Visibility.Collapsed;
            if (FindName("MenuRadarBtn") is FrameworkElement radarBtn) radarBtn.Visibility = _featureFlags.ChangeRadar ? Visibility.Visible : Visibility.Collapsed;
            if (FindName("MenuStarMapBtn") is FrameworkElement starBtn) starBtn.Visibility = _featureFlags.StarMap ? Visibility.Visible : Visibility.Collapsed;
            if (FindName("MenuTimeMachineBtn") is FrameworkElement tmBtn) tmBtn.Visibility = _featureFlags.TimeMachine ? Visibility.Visible : Visibility.Collapsed;
        }
        catch { }
    }

    private void MenuComet_Click(object sender, RoutedEventArgs e)
    {
        if (MenuPopup != null) MenuPopup.IsOpen = false;
        if (!_featureFlags.Comet) { ShowFeatureToast("Комета", "Функция выключена в настройках."); return; }
        _ = CreateCometTabAsync();
    }

    private void MenuBlackHole_Click(object sender, RoutedEventArgs e)
    {
        if (MenuPopup != null) MenuPopup.IsOpen = false;
        if (!_featureFlags.BlackHole) { ShowFeatureToast("Чёрная дыра", "Функция выключена в настройках."); return; }
        OpenBlackHoleSheet();
    }

    private void MenuCapsule_Click(object sender, RoutedEventArgs e)
    {
        if (MenuPopup != null) MenuPopup.IsOpen = false;
        if (!_featureFlags.TimeCapsule) { ShowFeatureToast("Капсула времени", "Функция выключена в настройках."); return; }
        var tab = _activeTab;
        if (tab == null || tab.IsClosed) return;
        OpenTimeCapsuleSheet(tab);
    }

    private void MenuMission_Click(object sender, RoutedEventArgs e)
    {
        if (MenuPopup != null) MenuPopup.IsOpen = false;
        if (!_featureFlags.MissionMode) { ShowFeatureToast("Режим миссии", "Функция выключена в настройках."); return; }
        OpenMissionSheet();
    }

    private void MenuRadar_Click(object sender, RoutedEventArgs e)
    {
        if (MenuPopup != null) MenuPopup.IsOpen = false;
        if (!_featureFlags.ChangeRadar) { ShowFeatureToast("Радар изменений", "Функция выключена в настройках."); return; }
        OpenRadarSheet();
    }

    private void MenuStarMap_Click(object sender, RoutedEventArgs e)
    {
        if (MenuPopup != null) MenuPopup.IsOpen = false;
        if (!_featureFlags.StarMap) { ShowFeatureToast("Звёздная карта", "Функция выключена в настройках."); return; }
        OpenStarMapSheet();
    }

    private void MissionPill_Click(object sender, RoutedEventArgs e)
    {
        if (!_featureFlags.MissionMode) return;
        OpenMissionSheet();
    }
}
