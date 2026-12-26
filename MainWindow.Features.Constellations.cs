using Astra.Services;
namespace Astra;

public partial class MainWindow
{
    // ───────────────────────────── Созвездия ─────────────────────────────
    // Если из одной вкладки открыто 3 и больше новых вкладок (ссылки, target=_blank,
    // window.open), ASTRA спрашивает: «Собрать в группу?». Используются существующие
    // группы вкладок. Без согласия вкладки не перемещаются, закреплённые не трогаем,
    // приватные и временные вкладки не участвуют.

    private readonly Dictionary<Guid, HashSet<Guid>> _constellationChildren = new();
    private readonly HashSet<Guid> _constellationPrompted = new();
    private Guid _constellationPromptOpener = Guid.Empty;

    private void InitConstellationsFeature()
    {
        // Постоянных данных нет: связи «открыто из вкладки» живут только в текущем сеансе.
    }

    private static string ClipConstellation(string? s, int max)
    {
        var t = (s ?? "").Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Trim();
        while (t.Contains("  ")) t = t.Replace("  ", " ");
        if (t.Length == 0) return "";
        return t.Length <= max ? t : t[..Math.Max(0, max - 1)].TrimEnd() + "…";
    }

    /// <summary>Запоминает, что вкладка child открыта из opener, и при 3+ таких вкладках предлагает собрать группу.</summary>
    private void NoteTabOpenedFrom(BrowserTab? opener, BrowserTab? child)
    {
        if (!_featuresReady || !_featureFlags.Constellations) return;
        if (opener == null || child == null) return;
        if (opener.IsClosed || child.IsClosed || child.IsPrivate || child.IsPinned) return;
        if (opener.Id == child.Id) return;
        if (IsEphemeralFeatureTab(child) || IsEphemeralFeatureTab(opener)) return;
        if (!_constellationChildren.TryGetValue(opener.Id, out var set))
        {
            set = new HashSet<Guid>();
            _constellationChildren[opener.Id] = set;
        }
        if (!set.Add(child.Id)) return;
        EvaluateConstellations(opener.Id);
    }

    private List<BrowserTab> ConstellationCandidates(Guid openerId)
    {
        if (!_constellationChildren.TryGetValue(openerId, out var set)) return new();
        var opener = _tabs.FirstOrDefault(t => t.Id == openerId && !t.IsClosed);
        if (opener == null || opener.IsPrivate) return new();
        var openIds = new HashSet<Guid>(_tabs.Where(t => !t.IsClosed).Select(t => t.Id));
        set.RemoveWhere(id => !openIds.Contains(id));
        return _tabs
            .Where(t => !t.IsClosed && !t.IsPrivate && !t.IsPinned && !IsEphemeralFeatureTab(t) &&
                        !ReferenceEquals(t, opener) && set.Contains(t.Id))
            .ToList();
    }

    private void EvaluateConstellations(Guid openerId)
    {
        if (!_featureFlags.Constellations || _isClosing || !_featuresReady) return;
        var opener = _tabs.FirstOrDefault(t => t.Id == openerId && !t.IsClosed);
        if (opener == null || opener.IsPrivate)
        {
            _constellationChildren.Remove(openerId);
            _constellationPrompted.Remove(openerId);
            return;
        }
        var candidates = ConstellationCandidates(openerId);
        if (candidates.Count < 3)
        {
            if (_constellationPromptOpener != openerId) _constellationPrompted.Remove(openerId);
            return;
        }
        if (_constellationPrompted.Contains(openerId) || _constellationPromptOpener == openerId) return;
        // Не перекрываем уже открытую карточку: спросим при следующем открытии/закрытии вкладки.
        if (_featureSheetHost != null) return;
        _constellationPrompted.Add(openerId);
        _constellationPromptOpener = openerId;

        var existing = GroupOfTab(opener);
        var newName = existing?.Name ?? ConstellationNewGroupName(opener);
        var list = string.Join(", ", candidates.Take(4).Select(c => "«" + ClipConstellation(string.IsNullOrWhiteSpace(c.Title) ? HostOfFeatureUrl(c.Url) : c.Title, 28) + "»"));
        if (candidates.Count > 4) list += $" и ещё {candidates.Count - 4}";
        var srcTitle = string.IsNullOrWhiteSpace(opener.Title) ? HostOfFeatureUrl(opener.Url) : ClipConstellation(opener.Title, 40);
        var message = $"Из вкладки «{srcTitle}» открыто {TabsWordRu(candidates.Count)}: {list}.\n\n" +
                      (existing != null
                          ? $"Добавить их в существующую группу «{existing.Name}»?"
                          : $"Собрать их в новую группу «{newName}»?") +
                      "\nЗакреплённые вкладки не перемещаются. Без вашего согласия ничего не изменится.";
        var openerSnapshot = openerId;
        ShowFeatureConfirm("Собрать вкладки в группу?", message, "Собрать в группу", () =>
        {
            if (_constellationPromptOpener == openerSnapshot) _constellationPromptOpener = Guid.Empty;
            _constellationPrompted.Remove(openerSnapshot);
            ApplyConstellationGroup(openerSnapshot);
        }, "Не сейчас", "Созвездия · вкладки из одного источника");
        // Закрытие карточки без согласия (крестик, Esc, клик мимо) снимает и флаг «спрашиваем»:
        // при следующем подходящем случае вопрос можно будет задать снова.
        var previousClosed = _featureSheetOnClosed;
        _featureSheetOnClosed = () =>
        {
            if (_constellationPromptOpener == openerSnapshot) _constellationPromptOpener = Guid.Empty;
            _constellationPrompted.Remove(openerSnapshot);
            try { previousClosed?.Invoke(); } catch { }
        };
    }

    private string ConstellationNewGroupName(BrowserTab opener)
    {
        var host = IsWebUrl(opener.Url) ? HostOfFeatureUrl(opener.Url).ToLowerInvariant() : "";
        if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];
        if (host.Length == 0 || host == "astra.newtab" || host.EndsWith(".newtab", StringComparison.Ordinal)) return NextGroupName();
        if (host.Length > TabGroupDefaults.MaxNameLength) host = host[..TabGroupDefaults.MaxNameLength].TrimEnd();
        var used = new HashSet<string>(_tabGroups.Select(g => g.Name), StringComparer.OrdinalIgnoreCase);
        return used.Contains(host) ? NextGroupName() : host;
    }

    private void ApplyConstellationGroup(Guid openerId)
    {
        if (!_featureFlags.Constellations || _isClosing) return;
        var opener = _tabs.FirstOrDefault(t => t.Id == openerId && !t.IsClosed);
        if (opener == null || opener.IsPrivate) return;
        var candidates = ConstellationCandidates(openerId);
        if (candidates.Count < 3) return;
        var group = GroupOfTab(opener);
        if (group == null)
        {
            if (_tabGroups.Count >= TabGroupDefaults.MaxGroups)
            {
                ShowFeatureToast("Созвездия",
                    $"Лимит: не больше {TabGroupDefaults.MaxGroups} групп вкладок. Расформируйте старую группу или соберите вкладки вручную.");
                return;
            }
            group = new TabGroupState
            {
                Id = NewGroupId(),
                Name = ConstellationNewGroupName(opener),
                Color = NextGroupColor(),
                Collapsed = false
            };
            _tabGroups.Add(group);
        }
        var added = 0;
        foreach (var c in candidates)
        {
            if (c.IsClosed || c.IsPinned || c.IsPrivate) continue;
            var already = string.Equals(c.GroupId, group.Id, StringComparison.Ordinal);
            if (AssignTabToGroup(c, group, refresh: false) && !already) added++;
        }
        if (added > 0)
        {
            PruneTabGroups();
            HideTabPreview();
            RefreshTabStripOrder();
            PersistSession();
            ShowToastOnActive($"Собрано в группу «{group.Name}»: {TabsWordRu(added)}");
        }
        // Согласие обработано: для этих вкладок повторно не спрашиваем. При раннем выходе
        // (кандидатов <3 или лимит групп) флаг не ставится — вопрос можно задать позже.
        _constellationPrompted.Add(openerId);
    }

    private void OnTabClosedConstellations(BrowserTab tab)
    {
        if (!_featuresReady) return;
        if (_constellationChildren.Remove(tab.Id))
        {
            _constellationPrompted.Remove(tab.Id);
            if (_constellationPromptOpener == tab.Id) _constellationPromptOpener = Guid.Empty;
        }
        if (_constellationChildren.Count == 0) return;
        foreach (var kv in _constellationChildren) kv.Value.Remove(tab.Id);
        foreach (var openerId in _constellationChildren.Keys.ToList())
        {
            if (!_tabs.Any(t => t.Id == openerId && !t.IsClosed))
            {
                _constellationChildren.Remove(openerId);
                _constellationPrompted.Remove(openerId);
                if (_constellationPromptOpener == openerId) _constellationPromptOpener = Guid.Empty;
                continue;
            }
            if (ConstellationCandidates(openerId).Count < 3 && _constellationPromptOpener != openerId)
                _constellationPrompted.Remove(openerId);
        }
    }

    /// <summary>Открывает вкладку из исходной вкладки (для «Созвездий»). Приватность наследуется от исходной.</summary>
    private void OpenTabFrom(BrowserTab opener, string url, bool? isPrivate = null)
    {
        _ = OpenTabFromAsync(opener, url, isPrivate ?? opener.IsPrivate);
    }

    private async Task OpenTabFromAsync(BrowserTab opener, string url, bool isPrivate = false)
    {
        try
        {
            var created = await CreateTabAsync(url, activate: true, isPrivate: isPrivate, opener: opener);
            if (created != null) NoteTabOpenedFrom(opener, created);
        }
        catch (Exception ex)
        {
            App.Log("OPEN TAB FROM: " + ex.Message);
        }
    }

    private void OnFeatureFlagsChangedConstellations()
    {
        if (!_featureFlags.Constellations) return;
        foreach (var openerId in _constellationChildren.Keys.ToList())
            try { EvaluateConstellations(openerId); } catch { }
    }
}
