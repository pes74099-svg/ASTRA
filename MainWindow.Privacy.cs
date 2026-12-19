using System.Net;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Astra.Services;

namespace Astra;

/// <summary>
/// Возможности защиты и сети в духе Firefox / Opera GX / Helium:
/// «только HTTPS» и сигналы GPC/DNT, скрытие cookie-баннеров и блокировка ping-маяков,
/// лимитер скорости сети и режим энергосбережения.
/// </summary>
public partial class MainWindow
{
    private static readonly int[] NetworkLimitPresets = { 0, 1024, 512, 256 };
    private bool _privacyHeaderErrorLogged;
    private readonly SemaphoreSlim _privacyScriptGate = new(1, 1);

    private void InitPrivacyFeatures()
    {
        // Настройки уже загружены из settings.json; каждый новый документ получает
        // конфигурацию защиты в ConfigureCoreAsync → InitCorePrivacyAsync.
    }

    private static string FormatNetLimit(int kbps) =>
        kbps <= 0 ? "выкл" : (kbps >= 1024 && kbps % 1024 == 0 ? (kbps / 1024) + " МБ/с" : kbps + " КБ/с");

    private string PrivacyConfigJson() => JsonSerializer.Serialize(new
    {
        cookieBanner = _settings.CookieBannerHiding,
        blockPings = _settings.BlockPings
    });

    /// <summary>Регистрирует скрипт защиты (cookie-баннеры, ping-маяки) и применяет сетевую политику к вкладке.</summary>
    private async Task InitCorePrivacyAsync(BrowserTab tab)
    {
        if (tab.IsClosed || !tab.CoreReady) return;
        await InstallPrivacyConfigScriptAsync(tab);
        if (tab.IsClosed || !tab.CoreReady) return;
        await ApplyTabPrivacyPolicyAsync(tab);
    }

    /// <summary>
    /// Переустанавливает документ-скрипт с текущей конфигурацией защиты, чтобы новые навигации
    /// в этой вкладке получали актуальные переключатели (а не снимок на момент создания WebView2).
    /// Конфигурация и основной скрипт регистрируются одним script id: иначе после переустановки
    /// PrivacyScript выполнялся бы раньше нового __astraPrivacyCfg и брал бы устаревшие значения.
    /// </summary>
    private async Task InstallPrivacyConfigScriptAsync(BrowserTab tab)
    {
        if (tab.IsClosed || !tab.CoreReady) return;
        await _privacyScriptGate.WaitAsync();
        try
        {
            if (tab.IsClosed || !tab.CoreReady) return;
            if (!string.IsNullOrEmpty(tab.PrivacyConfigScriptId))
            {
                var oldId = tab.PrivacyConfigScriptId;
                tab.PrivacyConfigScriptId = null;
                try { tab.Core.RemoveScriptToExecuteOnDocumentCreated(oldId); } catch { }
            }
            if (tab.IsClosed || !tab.CoreReady) return;
            var combined = "window.__astraPrivacyCfg = " + PrivacyConfigJson() + ";\n" + BrowserScripts.PrivacyScript;
            tab.PrivacyConfigScriptId = await tab.Core.AddScriptToExecuteOnDocumentCreatedAsync(combined);
        }
        catch (Exception ex)
        {
            App.Log("PRIVACY CONFIG SCRIPT: " + ex.Message);
        }
        finally
        {
            _privacyScriptGate.Release();
        }
    }

    private void PushPrivacyConfigToAllTabs() => _ = PushPrivacyConfigToAllTabsAsync();

    private async Task PushPrivacyConfigToAllTabsAsync()
    {
        var json = PrivacyConfigJson();
        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || !t.CoreReady) continue;
            await InstallPrivacyConfigScriptAsync(t);
            if (t.IsClosed || !t.CoreReady) continue;
            await ExecuteScriptSafe(t, $"window.__astraSetPrivacy && window.__astraSetPrivacy({json});");
        }
    }

    /// <summary>Побочные эффекты смены настроек защиты: живые вкладки получают новую политику без перезагрузки.</summary>
    private void ApplyPrivacySideEffects(bool oldCookieBanner, bool oldBlockPings, int oldNetLimitKbps, bool oldBatterySaver)
    {
        if (_settings.CookieBannerHiding != oldCookieBanner || _settings.BlockPings != oldBlockPings)
            PushPrivacyConfigToAllTabs();
        if (_settings.NetworkLimitKbps != oldNetLimitKbps)
        {
            App.Log("NET LIMIT set kbps=" + _settings.NetworkLimitKbps);
            _ = ApplyNetworkLimitToAllTabsAsync();
        }
        if (_settings.BatterySaver != oldBatterySaver)
        {
            App.Log("BATTERY SAVER set on=" + (_settings.BatterySaver ? "1" : "0"));
            _ = ApplyBatterySaverToAllTabsAsync();
            SyncNewTabParticles();
        }
    }

    // ───────────────────────────── «только HTTPS» (Firefox) ─────────────────────────────

    private static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        var h = host.Trim();
        if (h.StartsWith("[", StringComparison.Ordinal) && h.EndsWith("]", StringComparison.Ordinal))
            h = h[1..^1];
        if (string.Equals(h, "localhost", StringComparison.OrdinalIgnoreCase) ||
            h.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
            return true;
        return IPAddress.TryParse(h, out var ip) && IPAddress.IsLoopback(ip);
    }

    private static bool TryBuildHttpsOnlyUpgrade(string? rawUrl, out string upgraded)
    {
        upgraded = "";
        if (string.IsNullOrWhiteSpace(rawUrl)) return false;
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)) return false;
        if (string.IsNullOrEmpty(uri.Host) || IsLoopbackHost(uri.Host)) return false;
        try
        {
            var builder = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps };
            if (uri.IsDefaultPort || uri.Port == 80) builder.Port = -1;
            upgraded = builder.Uri.AbsoluteUri;
            return upgraded.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Проверяет, нужно ли поднять http-переход до https. Без побочных эффектов:
    /// вызывающий код сразу отменяет исходный переход (e.Cancel = true), и только затем
    /// логирует/показывает уведомление и запускает https-навигацию.
    /// </summary>
    private bool TryGetHttpsOnlyUpgrade(string? rawUrl, out string httpsUrl)
    {
        httpsUrl = "";
        if (!_settings.HttpsOnly) return false;
        return TryBuildHttpsOnlyUpgrade(rawUrl, out httpsUrl);
    }

    /// <summary>Журнал, уведомление и запуск https-перехода после отмены исходного http-перехода.</summary>
    private void CompleteHttpsOnlyUpgrade(BrowserTab tab, string rawUrl, string httpsUrl)
    {
        App.Log("HTTPS-ONLY upgrade " + rawUrl + " -> " + httpsUrl);
        try
        {
            if (!tab.IsClosed && tab.CoreReady)
                ShowPageToast(tab, "Только HTTPS: соединение защищено");
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (tab.IsClosed || !tab.CoreReady) return;
                NavigateTab(tab, httpsUrl);
            }), DispatcherPriority.Normal);
        }
        catch (Exception ex)
        {
            App.Log("HTTPS-ONLY: " + ex.Message);
        }
    }

    // ───────────────────────────── «выключить звук на сайте» (Chrome) ─────────────────────────────

    private static string HostOfUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl)) return "";
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri)) return "";
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return "";
        var host = (uri.Host ?? "").Trim().TrimEnd('.').ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];
        return host.Length <= 255 ? host : "";
    }

    private bool IsSiteMuted(string? rawUrl)
    {
        var host = HostOfUrl(rawUrl);
        if (host.Length == 0) return false;
        return _settings.MutedSites.Contains(host, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Применяет к вкладке эффективный звук: ручное «без звука» вкладки или mute сайта.</summary>
    private void ApplyTabMute(BrowserTab tab)
    {
        if (tab == null || tab.IsClosed) return;
        var effective = tab.ManualMute || IsSiteMuted(tab.Url);
        if (tab.CoreReady)
        {
            try
            {
                if (tab.Core.IsMuted != effective)
                {
                    tab.Core.IsMuted = effective;
                    App.Log("TAB MUTE applied tab=" + tab.Id + " muted=" + (effective ? "1" : "0"));
                }
                tab.IsMuted = tab.Core.IsMuted;
            }
            catch (Exception ex)
            {
                App.Log("TAB MUTE: " + ex.Message);
                tab.IsMuted = effective;
            }
        }
        else
        {
            tab.IsMuted = effective;
        }
        UpdateTabVisual(tab);
    }

    /// <summary>Постоянное «Выключить звук на сайте» в духе Chrome: хост запоминается в настройках.</summary>
    private void ToggleSiteMuteForTab(BrowserTab tab)
    {
        if (tab == null || tab.IsClosed) return;
        var host = HostOfUrl(tab.Url);
        if (host.Length == 0)
        {
            App.Log("SITE MUTE ignored: non-web page");
            if (tab.CoreReady && !tab.IsNewTab && !tab.IsInternal) ShowPageToast(tab, "Звук сайта доступен только на веб-страницах");
            return;
        }
        var wasMuted = _settings.MutedSites.Contains(host, StringComparer.OrdinalIgnoreCase);
        if (wasMuted)
        {
            _settings.MutedSites.RemoveAll(h => string.Equals(h, host, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            _settings.MutedSites.Add(host);
            if (_settings.MutedSites.Count > 500)
                _settings.MutedSites.RemoveRange(0, _settings.MutedSites.Count - 500);
        }
        SettingsStore.Save(_settings);
        foreach (var t in _tabs.ToList()) ApplyTabMute(t);
        App.Log("SITE MUTE host=" + host + " on=" + (wasMuted ? "0" : "1"));
        ShowPageToast(tab, wasMuted ? "Звук сайта включён: " + host : "Звук сайта выключен: " + host);
        UpdateToolbarButtons();
    }

    // ───────────────────────────── лимитер скорости сети (Opera GX) ─────────────────────────────

    private async Task ApplyTabPrivacyPolicyAsync(BrowserTab tab)
    {
        if (tab.IsClosed || !tab.CoreReady) return;
        await ApplyTabNetworkLimitAsync(tab, forceReset: false);
        if (tab.IsClosed || !tab.CoreReady) return;
        await ApplyTabBatterySaverAsync(tab, forceReset: false);
    }

    private async Task ApplyTabNetworkLimitAsync(BrowserTab tab, bool forceReset)
    {
        if (tab.IsClosed || !tab.CoreReady) return;
        try
        {
            var kbps = Math.Clamp(_settings.NetworkLimitKbps, 0, 102400);
            if (kbps <= 0 && !forceReset) return;
            if (kbps > 0)
            {
                await tab.Core.CallDevToolsProtocolMethodAsync("Network.enable", "{}");
                var bps = Math.Round(kbps * 1024.0, 0);
                var json = JsonSerializer.Serialize(new { offline = false, latency = 0, downloadThroughput = bps, uploadThroughput = bps });
                await tab.Core.CallDevToolsProtocolMethodAsync("Network.emulateNetworkConditions", json);
            }
            else
            {
                await tab.Core.CallDevToolsProtocolMethodAsync(
                    "Network.emulateNetworkConditions",
                    "{\"offline\":false,\"latency\":0,\"downloadThroughput\":-1,\"uploadThroughput\":-1}");
            }
        }
        catch (Exception ex)
        {
            App.Log("NET LIMIT ERROR: " + ex.Message);
        }
    }

    private async Task ApplyNetworkLimitToAllTabsAsync()
    {
        var kbps = Math.Clamp(_settings.NetworkLimitKbps, 0, 102400);
        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || !t.CoreReady) continue;
            await ApplyTabNetworkLimitAsync(t, forceReset: kbps <= 0);
        }
    }

    // ───────────────────────────── энергосбережение (Opera GX) ─────────────────────────────

    private async Task ApplyTabBatterySaverAsync(BrowserTab tab, bool forceReset)
    {
        if (tab.IsClosed || !tab.CoreReady) return;
        try
        {
            if (!_settings.BatterySaver && !forceReset) return;
            var value = _settings.BatterySaver ? "reduce" : "no-preference";
            var json = "{\"features\":[{\"name\":\"prefers-reduced-motion\",\"value\":\"" + value + "\"}]}";
            await tab.Core.CallDevToolsProtocolMethodAsync("Emulation.setEmulatedMedia", json);
        }
        catch (Exception ex)
        {
            App.Log("BATTERY SAVER ERROR: " + ex.Message);
        }
    }

    private async Task ApplyBatterySaverToAllTabsAsync()
    {
        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || !t.CoreReady) continue;
            await ApplyTabBatterySaverAsync(t, forceReset: !_settings.BatterySaver);
        }
    }

    // ───────────────────────────── переключатели из быстрых команд ─────────────────────────────

    private void UpdatePrivacySetting(Action mutate, string toast, string logTag)
    {
        var oldCookie = _settings.CookieBannerHiding;
        var oldPings = _settings.BlockPings;
        var oldNet = _settings.NetworkLimitKbps;
        var oldBattery = _settings.BatterySaver;
        mutate();
        SettingsStore.Save(_settings);
        ApplyPrivacySideEffects(oldCookie, oldPings, oldNet, oldBattery);
        BroadcastSettingsToNewTabs();
        App.Log("PRIVACY " + logTag);
        if (_activeTab != null && !_activeTab.IsClosed) ShowPageToast(_activeTab, toast);
    }

    private void ToggleHttpsOnlySetting()
    {
        var next = !_settings.HttpsOnly;
        UpdatePrivacySetting(() => _settings.HttpsOnly = next,
            next ? "Режим «только HTTPS» включён" : "Режим «только HTTPS» выключен",
            "httpsOnly=" + (next ? "1" : "0"));
    }

    private void TogglePrivacySignalsSetting()
    {
        var next = !_settings.PrivacySignals;
        UpdatePrivacySetting(() => _settings.PrivacySignals = next,
            next ? "Сигналы GPC и DNT включены" : "Сигналы GPC и DNT выключены",
            "privacySignals=" + (next ? "1" : "0"));
    }

    private void ToggleCookieBannerSetting()
    {
        var next = !_settings.CookieBannerHiding;
        UpdatePrivacySetting(() => _settings.CookieBannerHiding = next,
            next ? "Скрытие cookie-баннеров включено" : "Скрытие cookie-баннеров выключено",
            "cookieBanner=" + (next ? "1" : "0"));
    }

    private void ToggleBlockPingsSetting()
    {
        var next = !_settings.BlockPings;
        UpdatePrivacySetting(() => _settings.BlockPings = next,
            next ? "Блокировка ping-маяков включена" : "Блокировка ping-маяков выключена",
            "blockPings=" + (next ? "1" : "0"));
    }

    private void ToggleBatterySaverSetting()
    {
        var next = !_settings.BatterySaver;
        UpdatePrivacySetting(() => _settings.BatterySaver = next,
            next ? "Энергосбережение включено" : "Энергосбережение выключено",
            "batterySaver=" + (next ? "1" : "0"));
    }

    private void CycleNetworkLimitSetting()
    {
        var idx = Array.IndexOf(NetworkLimitPresets, _settings.NetworkLimitKbps);
        var next = NetworkLimitPresets[(idx + 1) % NetworkLimitPresets.Length];
        UpdatePrivacySetting(() => _settings.NetworkLimitKbps = next,
            "Лимитер скорости сети: " + FormatNetLimit(next),
            "netLimit=" + next);
    }
}
