using System.Text.Json;
using Sistema = System;

namespace Astra;

public partial class MainWindow
{
    // ───────────────────────────── Орбита ─────────────────────────────
    // Правая кнопка мыши удерживается 300 мс на странице: вокруг курсора появляются
    // 6 последних вкладок. Отпускание на вкладке переключает, мимо или Esc — закрывает.
    // Отрисовка и ввод — в закрытом Shadow DOM страницы; названия вкладок в DOM сайта не попадают.

    private Guid _orbitTabId = Guid.Empty;
    private HashSet<Guid> _orbitIds = new();

    private void ResetOrbitSession()
    {
        _orbitTabId = Guid.Empty;
        _orbitIds.Clear();
    }

    private void InitOrbitFeature()
    {
        // Постоянных данных и таймеров нет: функция работает только в момент жеста.
    }

    private void OnActiveTabChangedOrbit(BrowserTab? prev, BrowserTab tab)
    {
        // Свежесть вкладок ведёт OnActiveTabChangedFeatures.
        if (_orbitTabId != Guid.Empty && _orbitTabId != tab.Id) ResetOrbitSession();
    }

    private void OnTabClosedOrbit(BrowserTab tab)
    {
        _tabRecency.Remove(tab.Id);
        if (_orbitTabId == tab.Id) ResetOrbitSession();
    }

    private void HandleOrbitMessage(BrowserTab tab, string type, JsonElement root)
    {
        if (type == "orbitShow")
        {
            if (!ReferenceEquals(tab, _activeTab)) return;
            var x = root.TryGetProperty("x", out var xe) && xe.ValueKind == JsonValueKind.Number ? xe.GetDouble() : 0;
            var y = root.TryGetProperty("y", out var ye) && ye.ValueKind == JsonValueKind.Number ? ye.GetDouble() : 0;
            var (items, ids) = BuildOrbitItems(tab);
            _orbitTabId = tab.Id;
            _orbitIds = ids;
            SendFeatureMessage(tab, new { __astraFeat = true, type = "orbitItems", x, y, items });
            return;
        }
        if (type == "orbitPick")
        {
            // Выбор принимается только в рамках показа, который инициировал сам пользователь.
            if (!ReferenceEquals(tab, _activeTab) || _orbitTabId != tab.Id) return;
            if (!root.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String) return;
            if (!Guid.TryParse(idEl.GetString(), out var id) || !_orbitIds.Contains(id)) return;
            ResetOrbitSession();
            var target = _tabs.FirstOrDefault(t => !t.IsClosed && t.Id == id);
            if (target == null) return;
            SetActiveTab(target, true);
            FocusActiveContent();
            return;
        }
    }

    private (List<object> items, HashSet<Guid> ids) BuildOrbitItems(BrowserTab current)
    {
        var list = new List<(BrowserTab tab, long recency, int index)>();
        for (var i = 0; i < _tabs.Count; i++)
        {
            var t = _tabs[i];
            if (t.IsClosed || ReferenceEquals(t, current) || t.IsPrivate) continue;
            _tabRecency.TryGetValue(t.Id, out var rec);
            list.Add((t, rec, i));
        }
        var chosen = list
            .OrderByDescending(x => x.recency)
            .ThenBy(x => x.index)
            .Take(6)
            .ToList();
        var ids = new HashSet<Guid>(chosen.Select(x => x.tab.Id));
        var ordered = chosen
            .Select(x => (object)new
            {
                id = x.tab.Id.ToString(),
                title = string.IsNullOrWhiteSpace(x.tab.Title) ? "Новая вкладка" : x.tab.Title,
                // Полный адрес (с параметрами и токенами) в страницу не передаём — только домен.
                host = HostOfFeatureUrl(x.tab.Url)
            })
            .ToList();
        return (ordered, ids);
    }
}
