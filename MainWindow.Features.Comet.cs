using System.Text.Json;
using System.Windows.Threading;

namespace Astra;

public partial class MainWindow
{
    // ───────────────────────────── Комета ─────────────────────────────
    // Временная вкладка: не пишется в историю, сессию и рабочие пространства.
    // Закрывается после 10 минут простоя; за 30 секунд показывается кнопка «Оставить».
    // Не закрывается, пока играет звук, идёт загрузка/загрузка страницы или заполнена форма.

    private sealed class CometInfo
    {
        public long Deadline;
        public bool Warned;
    }

    private readonly Dictionary<Guid, CometInfo> _cometTabs = new();
    private DispatcherTimer? _cometTimer;
    private const long CometIdleMs = 10 * 60 * 1000;
    private const long CometWarnMs = 30 * 1000;
    private bool _cometProcessing;

    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private void InitCometFeature()
    {
        // Состояние Кометы намеренно не сохраняется: после перезапуска временных вкладок нет.
    }

    private async Task CreateCometTabAsync()
    {
        if (!_featureFlags.Comet || _isClosing || _env == null) return;
        try
        {
            var tab = await CreateTabAsync(NewTabUrl(), activate: true);
            if (tab == null) return;
            _ephemeralFeatureTabs.Add(tab.Id);
            _cometTabs[tab.Id] = new CometInfo { Deadline = NowMs() + CometIdleMs };
            SendCometState(tab);
            ScheduleCometTimer();
            ShowFeatureToast("Комета", "Временная вкладка: не попадает в историю и сессию и закроется после 10 минут простоя.");
        }
        catch (Exception ex)
        {
            App.Log("COMET CREATE: " + ex.Message);
        }
    }

    private void SendCometState(BrowserTab? tab)
    {
        if (tab == null || tab.IsClosed) return;
        if (!_cometTabs.ContainsKey(tab.Id)) return;
        SendFeatureMessage(tab, new { __astraFeat = true, type = "cometState", active = true });
    }

    private void TouchComet(BrowserTab? tab)
    {
        if (tab == null || tab.IsClosed) return;
        if (!_cometTabs.TryGetValue(tab.Id, out var info)) return;
        info.Deadline = NowMs() + CometIdleMs;
        if (info.Warned)
        {
            info.Warned = false;
            SendFeatureMessage(tab, new { __astraFeat = true, type = "cometWarnHide" });
        }
        ScheduleCometTimer();
    }

    private void OnActiveTabChangedComet(BrowserTab? prev, BrowserTab tab)
    {
        if (_cometTabs.Count == 0) return;
        if (_cometTabs.ContainsKey(tab.Id))
        {
            TouchComet(tab);
            SendCometState(tab);
        }
    }

    private void OnNavigationCompletedComet(BrowserTab tab, bool success)
    {
        if (_cometTabs.Count == 0) return;
        if (!_cometTabs.TryGetValue(tab.Id, out var info)) return;
        // Переход — активность вкладки: отсчёт простоя начинается заново.
        info.Deadline = NowMs() + CometIdleMs;
        info.Warned = false;
        SendCometState(tab);
        ScheduleCometTimer();
    }

    private void OnTabClosedComet(BrowserTab tab)
    {
        if (_cometTabs.Remove(tab.Id)) ScheduleCometTimer();
    }

    private void HandleCometMessage(BrowserTab tab, string type, JsonElement root)
    {
        if (!_cometTabs.ContainsKey(tab.Id)) return;
        if (type == "cometActivity")
        {
            TouchComet(tab);
        }
        else if (type == "cometKeep")
        {
            var info = _cometTabs.TryGetValue(tab.Id, out var i) ? i : null;
            if (info != null)
            {
                info.Deadline = NowMs() + CometIdleMs;
                info.Warned = false;
            }
            SendFeatureMessage(tab, new { __astraFeat = true, type = "cometWarnHide" });
            SendCometState(tab);
            ScheduleCometTimer();
        }
    }

    private void OnFeaturePowerResumeComet()
    {
        if (_cometTabs.Count == 0) return;
        var now = NowMs();
        if (_cometTabs.Values.Any(i => i.Deadline <= now)) _ = ProcessCometTimersAsync();
        else ScheduleCometTimer();
    }

    private void ScheduleCometTimer()
    {
        if (_isClosing) return;
        GetCometNearestEvent(out var hasAny, out var nearest);
        if (!hasAny)
        {
            try { _cometTimer?.Stop(); } catch { }
            return;
        }
        _cometTimer ??= CreateCometTimer();
        var delay = Math.Max(60, nearest - NowMs());
        // Не ставим таймер на часы вперёд: после сна или смены часов всё равно пересчитаем.
        if (delay > 10 * 60 * 1000) delay = 10 * 60 * 1000;
        try
        {
            _cometTimer.Stop();
            _cometTimer.Interval = TimeSpan.FromMilliseconds(delay);
            _cometTimer.Start();
        }
        catch { }
    }

    private void GetCometNearestEvent(out bool hasAny, out long nearest)
    {
        hasAny = false;
        nearest = long.MaxValue;
        var now = NowMs();
        foreach (var kv in _cometTabs)
        {
            var tab = _tabs.FirstOrDefault(t => t.Id == kv.Key && !t.IsClosed);
            if (tab == null) continue;
            hasAny = true;
            var eventAt = kv.Value.Warned ? kv.Value.Deadline : kv.Value.Deadline - CometWarnMs;
            if (eventAt <= now) eventAt = now + 20;
            if (eventAt < nearest) nearest = eventAt;
        }
    }

    private DispatcherTimer CreateCometTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        timer.Tick += (_, _) =>
        {
            try { timer.Stop(); } catch { }
            _ = ProcessCometTimersAsync();
        };
        return timer;
    }

    private async Task ProcessCometTimersAsync()
    {
        if (_cometProcessing || _isClosing) return;
        _cometProcessing = true;
        try
        {
            var now = NowMs();
            foreach (var kv in _cometTabs.ToList())
            {
                if (_isClosing) break;
                var tab = _tabs.FirstOrDefault(t => t.Id == kv.Key && !t.IsClosed);
                if (tab == null) { _cometTabs.Remove(kv.Key); continue; }
                var info = kv.Value;
                if (!info.Warned && now >= info.Deadline - CometWarnMs)
                {
                    info.Warned = true;
                    var left = (int)Math.Max(1, (info.Deadline - now + 999) / 1000);
                    SendFeatureMessage(tab, new { __astraFeat = true, type = "cometWarn", secondsLeft = left });
                }
                if (now >= info.Deadline)
                    await TryCloseOrDeferCometAsync(tab, info);
            }
        }
        catch (Exception ex)
        {
            App.Log("COMET TIMER: " + ex.Message);
        }
        finally
        {
            _cometProcessing = false;
            if (!_isClosing) ScheduleCometTimer();
        }
    }

    private async Task TryCloseOrDeferCometAsync(BrowserTab tab, CometInfo info)
    {
        if (tab.IsClosed) { _cometTabs.Remove(tab.Id); return; }
        var busy = false;
        try
        {
            if (tab.IsLoading) busy = true;
            if (!busy && (tab.IsPlayingAudio || (tab.CoreReady && tab.Core.IsDocumentPlayingAudio))) busy = true;
            if (!busy && _downloads.Items.Any(d => d.State is "active" or "paused" or "queued")) busy = true;
            if (!busy && tab.CoreReady)
            {
                var raw = await tab.Core.ExecuteScriptAsync("!!(window.__astraCometBusy && window.__astraCometBusy())");
                if (tab.IsClosed) { _cometTabs.Remove(tab.Id); return; }
                if (string.Equals(raw?.Trim().Trim('"'), "true", StringComparison.OrdinalIgnoreCase)) busy = true;
            }
        }
        catch { /* если страницу нельзя опросить, не рискуем закрывать */ busy = true; }
        if (tab.IsClosed) { _cometTabs.Remove(tab.Id); return; }

        if (busy)
        {
            // Звук, загрузка или заполненная форма: откладываем закрытие и проверяем позже.
            info.Deadline = NowMs() + 60_000;
            info.Warned = false;
            SendFeatureMessage(tab, new { __astraFeat = true, type = "cometWarnHide" });
            SendCometState(tab);
            return;
        }

        _cometTabs.Remove(tab.Id);
        // Вкладка остаётся эфемерной до CloseTab: в историю, сессию и «недавно закрытые» не попадёт.
        CloseTab(tab);
    }

    private void StopCometTimers()
    {
        try { _cometTimer?.Stop(); } catch { }
    }

    /// <summary>При выключении функции существующие кометы становятся обычными вкладками.</summary>
    private void CloseAllCometBanners()
    {
        try { _cometTimer?.Stop(); } catch { }
        foreach (var id in _cometTabs.Keys.ToList())
        {
            _ephemeralFeatureTabs.Remove(id);
            var t = _tabs.FirstOrDefault(x => x.Id == id && !x.IsClosed);
            if (t != null) SendFeatureMessage(t, new { __astraFeat = true, type = "cometWarnHide" });
        }
        _cometTabs.Clear();
    }
}
