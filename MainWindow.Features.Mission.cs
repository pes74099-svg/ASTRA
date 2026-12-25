using Astra.Services;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Astra;

public partial class MainWindow
{
    // ───────────────────────────── Режим миссии ─────────────────────────────
    // Цель, время и список сайтов. На сайтах из списка страница показывает цель и
    // оставшееся время, у адресной строки — маленький таймер. Досрочный выход — с
    // подтверждением. Состояние хранится в features/mission.json и переживает перезапуск.

    private MissionState _mission = new();
    private DispatcherTimer? _missionTimer;

    private void InitMissionFeature()
    {
        try
        {
            _mission = FeatureStore.LoadMission();
            _mission.Goal = (_mission.Goal ?? "").Trim();
            _mission.Sites = NormalizeMissionSites(string.Join("\n", _mission.Sites ?? new List<string>()));
            if (_mission.Active && _mission.EndsAt <= NowMs())
            {
                _mission.Active = false;
                FeatureStore.SaveNow("mission", _mission);
            }
        }
        catch (Exception ex)
        {
            App.Log("MISSION INIT: " + ex.Message);
            _mission = new MissionState();
        }
    }

    private void OnLoadedMission()
    {
        ResumeMissionFromStore();
    }

    private void ResumeMissionFromStore()
    {
        if (!_featureFlags.MissionMode) { UpdateMissionPill(); return; }
        if (_mission.Active && _mission.EndsAt > NowMs())
        {
            StartMissionTimer();
            UpdateMissionPill();
            _ = BroadcastMissionStateAsync();
        }
        else
        {
            if (_mission.Active) { _mission.Active = false; FeatureStore.SaveNow("mission", _mission); }
            StopMissionTimer();
            UpdateMissionPill();
        }
    }

    private void SaveMission() => FeatureStore.SaveNow("mission", _mission);

    private static List<string> NormalizeMissionSites(string? raw)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var token in Regex.Split(raw ?? "", @"[\s,;]+"))
        {
            var s = token.Trim().TrimEnd('/');
            if (s.Length == 0) continue;
            var host = s;
            if (Uri.TryCreate(s.Contains("://") ? s : "https://" + s, UriKind.Absolute, out var u))
            {
                host = u.Host;
            }
            else
            {
                var slash = host.IndexOf('/');
                if (slash >= 0) host = host[..slash];
            }
            host = host.Trim().Trim('.').ToLowerInvariant();
            if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];
            if (host.Length == 0 || host.Length > 120) continue;
            if (!host.Contains('.') && host != "localhost") continue;
            if (!Regex.IsMatch(host, @"^[a-z0-9.\-:\[\]]+$")) continue;
            if (seen.Add(host)) result.Add(host);
            if (result.Count >= 60) break;
        }
        return result;
    }

    private string CurrentMissionHost()
    {
        var tab = _activeTab;
        if (tab == null || tab.IsClosed || tab.IsPrivate || !IsWebUrl(tab.Url)) return "";
        var h = HostOfFeatureUrl(tab.Url).ToLowerInvariant();
        return h.StartsWith("www.", StringComparison.Ordinal) ? h[4..] : h;
    }

    private bool HostMatchesMission(string host)
    {
        if (string.IsNullOrWhiteSpace(host) || _mission.Sites == null || _mission.Sites.Count == 0) return false;
        host = host.Trim().Trim('.').ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];
        foreach (var site in _mission.Sites)
        {
            if (string.Equals(host, site, StringComparison.OrdinalIgnoreCase)) return true;
            if (host.EndsWith("." + site, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static string FormatMissionRemaining(long ms)
    {
        var sec = Math.Max(0, (long)Math.Ceiling(ms / 1000.0));
        var h = sec / 3600;
        var m = (sec % 3600) / 60;
        var s = sec % 60;
        return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m:00}:{s:00}";
    }

    private void UpdateMissionPill()
    {
        try
        {
            if (!_featureFlags.MissionMode || !_mission.Active || _mission.EndsAt <= 0)
            {
                MissionPill.Visibility = Visibility.Collapsed;
                return;
            }
            var left = _mission.EndsAt - NowMs();
            MissionPill.Visibility = Visibility.Visible;
            MissionPillText.Text = "◎ " + FormatMissionRemaining(left);
            var goal = string.IsNullOrWhiteSpace(_mission.Goal) ? "Без названия" : _mission.Goal;
            MissionPill.ToolTip = $"Режим миссии: {goal} · осталось {FormatMissionRemaining(left)}. Нажмите, чтобы открыть или завершить.";
        }
        catch { }
    }

    private void UpdateMissionHint()
    {
        if (FindName("MenuMissionHint") is TextBlock tb)
            tb.Text = _mission.Active && _mission.EndsAt > NowMs() ? FormatMissionRemaining(_mission.EndsAt - NowMs()) : "выкл";
    }

    private void StartMissionTimer()
    {
        if (_missionTimer == null)
        {
            _missionTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            _missionTimer.Tick += (_, _) =>
            {
                if (!_featureFlags.MissionMode || !_mission.Active) { StopMissionTimer(); UpdateMissionPill(); UpdateMissionHint(); return; }
                if (NowMs() >= _mission.EndsAt)
                {
                    EndMission(expired: true);
                    return;
                }
                UpdateMissionPill();
                UpdateMissionHint();
            };
        }
        _missionTimer.Start();
    }

    private void StopMissionTimer()
    {
        try { _missionTimer?.Stop(); } catch { }
    }

    private void OnFeaturePowerResumeMission() => ResumeMissionFromStore();

    private async Task BroadcastMissionStateAsync()
    {
        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || !t.CoreReady) continue;
            try { await RefreshMissionForTabAsync(t); } catch { }
        }
    }

    private async Task RefreshMissionForTabAsync(BrowserTab tab)
    {
        await Task.CompletedTask;
        if (tab == null || tab.IsClosed || !tab.CoreReady) return;
        if (tab.IsPrivate || IsEphemeralFeatureTab(tab))
        {
            SendFeatureMessage(tab, new { __astraFeat = true, type = "missionClear" });
            return;
        }
        if (!_featureFlags.MissionMode || !_mission.Active || _mission.EndsAt <= 0)
        {
            SendFeatureMessage(tab, new { __astraFeat = true, type = "missionClear" });
            return;
        }
        if (!IsWebUrl(tab.Url))
        {
            SendFeatureMessage(tab, new { __astraFeat = true, type = "missionClear" });
            return;
        }
        var host = HostOfFeatureUrl(tab.Url).ToLowerInvariant();
        if (!HostMatchesMission(host))
        {
            SendFeatureMessage(tab, new { __astraFeat = true, type = "missionClear" });
            return;
        }
        var left = Math.Max(0, _mission.EndsAt - NowMs());
        var remainingSec = (long)Math.Ceiling(left / 1000.0);
        SendFeatureMessage(tab, new
        {
            __astraFeat = true,
            type = "missionState",
            active = true,
            goal = _mission.Goal,
            endsAt = _mission.EndsAt,
            remainingSec,
            sites = _mission.Sites
        });
    }

    private void OnNavigationCompletedMission(BrowserTab tab, bool success)
    {
        if (!_featureFlags.MissionMode || !_mission.Active) return;
        _ = RefreshMissionForTabAsync(tab);
    }

    private void OnActiveTabChangedMission(BrowserTab? prev, BrowserTab tab)
    {
        if (!_featureFlags.MissionMode || !_mission.Active) return;
        if (IsWebUrl(tab.Url)) _ = RefreshMissionForTabAsync(tab);
    }

    private void OnHistoryChangedMission(BrowserTab tab)
    {
        if (!_featureFlags.MissionMode || !_mission.Active) return;
        _ = RefreshMissionForTabAsync(tab);
    }

    private void StartMission(string goal, int minutes, List<string> sites)
    {
        if (!_featureFlags.MissionMode) return;
        var now = NowMs();
        _mission = new MissionState
        {
            Active = true,
            Goal = goal,
            StartedAt = now,
            EndsAt = now + (long)Math.Max(1, minutes) * 60 * 1000,
            Sites = sites
        };
        SaveMission();
        StartMissionTimer();
        UpdateMissionPill();
        UpdateMissionHint();
        _ = BroadcastMissionStateAsync();
        ShowFeatureToast("Режим миссии", $"Цель: «{goal}» · {minutes} мин · сайтов: {sites.Count}. Таймер — у адресной строки.");
    }

    private void EndMission(bool expired)
    {
        if (!_mission.Active) return;
        var goal = _mission.Goal;
        _mission.Active = false;
        SaveMission();
        StopMissionTimer();
        UpdateMissionPill();
        UpdateMissionHint();
        _ = BroadcastMissionStateAsync();
        ShowFeatureToast("Режим миссии", expired ? $"Время вышло. Цель: «{goal}»." : $"Миссия завершена досрочно. Цель: «{goal}».");
    }

    private void OpenMissionSheet()
    {
        if (!_featureFlags.MissionMode) return;
        if (_mission.Active && _mission.EndsAt > NowMs())
        {
            var left = _mission.EndsAt - NowMs();
            var body = OpenFeatureSheet("Режим миссии", "Миссия идёт. На сайтах из списка показывается цель и остаток времени.", 520, 520);
            var card = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(13, 11, 13, 11), Margin = new Thickness(0, 0, 0, 12) };
            card.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "ChromeBorder");
            var cs = new StackPanel();
            cs.Children.Add(MakeSheetText("Цель", 10.5, "MutedBrush", false));
            var goalTb = MakeSheetText(_mission.Goal, 14, "TextBrush", true, true);
            goalTb.Margin = new Thickness(0, 2, 0, 8);
            cs.Children.Add(goalTb);
            var timeRow = new StackPanel { Orientation = Orientation.Horizontal };
            timeRow.Children.Add(MakeSheetText("Осталось: ", 12.5, "MutedBrush", false));
            var rem = MakeSheetText(FormatMissionRemaining(left), 15, "AccentInkBrush", false, true);
            timeRow.Children.Add(rem);
            cs.Children.Add(timeRow);
            var until = "До " + DateTimeOffset.FromUnixTimeMilliseconds(_mission.EndsAt).ToLocalTime().ToString("HH:mm");
            var u = MakeSheetText(until + " · сайтов: " + _mission.Sites.Count, 11, "MutedBrush", false);
            u.Margin = new Thickness(0, 4, 0, 0);
            cs.Children.Add(u);
            card.Child = cs;
            body.Children.Add(card);
            var siteTitle = MakeSheetText("Сайты под наблюдением", 12, "Text2Brush", false, true);
            siteTitle.Margin = new Thickness(0, 0, 0, 5);
            body.Children.Add(siteTitle);
            var sitesText = MakeSheetText(_mission.Sites.Count == 0 ? "Список пуст — оверлей не показывается ни на одном сайте." : string.Join(", ", _mission.Sites), 11.5, "MutedBrush", true);
            sitesText.Margin = new Thickness(0, 0, 0, 14);
            sitesText.LineHeight = 17;
            body.Children.Add(sitesText);
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            actions.Children.Add(MakeDangerSheetButton("Завершить досрочно", () =>
            {
                ShowFeatureConfirm("Завершить миссию?", $"Режим миссии будет завершён досрочно. Цель: «{_mission.Goal}». Оставшееся время: {FormatMissionRemaining(_mission.EndsAt - NowMs())}.", "Завершить", () => EndMission(false), "Остаться");
            }));
            actions.Children.Add(MakeSheetButton("Свернуть", false, CloseFeatureSheet));
            body.Children.Add(actions);
            return;
        }

        var setup = OpenFeatureSheet("Режим миссии", "Цель, время и сайты, которые будут показывать цель и обратный отсчёт. У адресной строки появится маленький таймер.", 540, 620);
        setup.Children.Add(MakeSheetText("Цель", 12, "Text2Brush", false, true));
        var goalFrame = MakeSheetInputFrame("Например: дописать отчёт", out var goalBox, 34, false, 10);
        setup.Children.Add(goalFrame);
        setup.Children.Add(MakeSheetText("Время, минут (1–1440)", 12, "Text2Brush", false, true));
        var timeFrame = MakeSheetInputFrame("25", out var minutesBox, 34, false, 10);
        minutesBox.Text = "25";
        minutesBox.MaxLength = 4;
        setup.Children.Add(timeFrame);
        setup.Children.Add(MakeSheetText("Сайты (домены через запятую или с новой строки)", 12, "Text2Brush", false, true));
        var sitesFrame = MakeSheetInputFrame("example.com, youtube.com", out var sitesBox, 86, true, 4, 78);
        var curHost = CurrentMissionHost();
        sitesBox.Text = curHost;
        setup.Children.Add(sitesFrame);
        var helpSites = MakeSheetText("Поддомены учитываются: youtube.com включает www.youtube.com и m.youtube.com. Если оставить поле пустым, сайты не будут показывать оверлей, а таймер у адреса останется.", 10.5, "MutedBrush", true);
        helpSites.Margin = new Thickness(0, 0, 0, 6);
        setup.Children.Add(helpSites);
        var err = MakeSheetText("", 11, "DangerBrush", true);
        err.Margin = new Thickness(0, 0, 0, 4);
        setup.Children.Add(err);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        row.Children.Add(MakeSheetButton("Начать миссию", true, () =>
        {
            var goal = (goalBox.Text ?? "").Trim();
            if (goal.Length == 0) { err.Text = "Введите цель миссии."; goalBox.Focus(); return; }
            if (goal.Length > 120) goal = goal[..120];
            if (!int.TryParse((minutesBox.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var mins) || mins < 1 || mins > 1440)
            {
                err.Text = "Время — целое число минут от 1 до 1440 (например, 25).";
                minutesBox.Focus();
                return;
            }
            var sites = NormalizeMissionSites(sitesBox.Text);
            if ((sitesBox.Text ?? "").Trim().Length > 0 && sites.Count == 0)
            {
                err.Text = "Не понял ни один домен. Пример: youtube.com, github.com.";
                sitesBox.Focus();
                return;
            }
            CloseFeatureSheet();
            StartMission(goal, mins, sites);
        }));
        row.Children.Add(MakeSheetButton("Отмена", false, CloseFeatureSheet));
        setup.Children.Add(row);
        try { goalBox.Focus(); } catch { }
    }
}
