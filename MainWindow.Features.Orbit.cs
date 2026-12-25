using System.Text.Json;
using Sistema = System;

namespace Astra;

public partial class MainWindow
{
    // ───────────────────────────── Орбита ─────────────────────────────
    // Правая кнопка мыши удерживается 300 мс на странице: вокруг курсора появляются
    // 6 последних вкладок. Отпускание на вкладке переключает, мимо или Esc — закрывает.
    // Отрисовка и ввод — в закрытом Shadow DOM страницы; названия вкладок в DOM сайта не попадают.

    private void InitOrbitFeature()
    {
        // Постоянных данных и таймеров нет: функция работает только в момент жеста.
    }

    private void OnActiveTabChangedOrbit(BrowserTab? prev, BrowserTab tab)
    {
        // Свежесть вкладок ведёт OnActiveTabChangedFeatures; здесь дополнительных действий нет.
    }

    private void OnTabClosedOrbit(BrowserTab tab)
    {
        _tabRecency.Remove(tab.Id);
    }

    private void HandleOrbitMessage(BrowserTab tab, string type, JsonElement root)
    {
        if (type == "orbitShow")
        {
            if (!ReferenceEquals(tab, _activeTab)) return;
            var x = root.TryGetProperty("x", out var xe) && xe.ValueKind == JsonValueKind.Number ? xe.GetDouble() : 0;
            var y = root.TryGetProperty("y", out var ye) && ye.ValueKind == JsonValueKind.Number ? ye.GetDouble() : 0;
            var items = BuildOrbitItems(tab);
            SendFeatureMessage(tab, new { __astraFeat = true, type = "orbitItems", x, y, items });
            return;
        }
        if (type == "orbitPick")
        {
            if (!root.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String) return;
            if (!Guid.TryParse(idEl.GetString(), out var id)) return;
            var target = _tabs.FirstOrDefault(t => !t.IsClosed && t.Id == id);
            if (target == null) return;
            SetActiveTab(target, true);
            FocusActiveContent();
        }
    }

    private List<object> BuildOrbitItems(BrowserTab current)
    {
        var list = new List<(BrowserTab tab, long recency, int index)>();
        for (var i = 0; i < _tabs.Count; i++)
        {
            var t = _tabs[i];
            if (t.IsClosed || ReferenceEquals(t, current) || t.IsPrivate) continue;
            _tabRecency.TryGetValue(t.Id, out var rec);
            list.Add((t, rec, i));
        }
        var ordered = list
            .OrderByDescending(x => x.recency)
            .ThenBy(x => x.index)
            .Take(6)
            .Select(x => (object)new
            {
                id = x.tab.Id.ToString(),
                title = string.IsNullOrWhiteSpace(x.tab.Title) ? "Новая вкладка" : x.tab.Title,
                url = x.tab.Url ?? ""
            })
            .ToList();
        return ordered;
    }
}
