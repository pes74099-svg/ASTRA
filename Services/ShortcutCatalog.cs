using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Astra.Services;

/// <summary>
/// Каталог переназначаемых горячих клавиш ASTRA. Один источник истины для настроек,
/// редактора в новой вкладке, внедряемого скрипта страниц и обработчика WPF.
/// </summary>
public sealed class ShortcutDef
{
    public string Action { get; init; } = "";
    public string Label { get; init; } = "";
    public string Group { get; init; } = "";
    public string DefaultChord { get; init; } = "";
}

public static class ShortcutCatalog
{
    public static readonly IReadOnlyList<ShortcutDef> Definitions = new List<ShortcutDef>
    {
        new() { Action = "newtab", Label = "Новая вкладка", Group = "Вкладки", DefaultChord = "ctrl+t" },
        new() { Action = "privatenewtab", Label = "Приватная вкладка", Group = "Вкладки", DefaultChord = "ctrl+shift+n" },
        new() { Action = "closetab", Label = "Закрыть вкладку", Group = "Вкладки", DefaultChord = "ctrl+w" },
        new() { Action = "reopentab", Label = "Восстановить закрытую вкладку", Group = "Вкладки", DefaultChord = "ctrl+shift+t" },
        new() { Action = "nexttab", Label = "Следующая вкладка", Group = "Вкладки", DefaultChord = "ctrl+tab" },
        new() { Action = "prevtab", Label = "Предыдущая вкладка", Group = "Вкладки", DefaultChord = "ctrl+shift+tab" },
        new() { Action = "tabsearch", Label = "Поиск по вкладкам", Group = "Вкладки", DefaultChord = "ctrl+shift+a" },
        new() { Action = "workspaces", Label = "Рабочие пространства", Group = "Вкладки", DefaultChord = "ctrl+shift+k" },

        new() { Action = "focusaddr", Label = "Адресная строка", Group = "Навигация", DefaultChord = "ctrl+l" },
        new() { Action = "find", Label = "Найти на странице", Group = "Навигация", DefaultChord = "ctrl+f" },
        new() { Action = "history", Label = "История", Group = "Навигация", DefaultChord = "ctrl+h" },
        new() { Action = "downloads", Label = "Загрузки", Group = "Навигация", DefaultChord = "ctrl+j" },
        new() { Action = "hardreload", Label = "Обновить без кэша", Group = "Навигация", DefaultChord = "ctrl+shift+r" },
        new() { Action = "sidebar", Label = "Боковая панель", Group = "Навигация", DefaultChord = "ctrl+b" },
        new() { Action = "verticaltabs", Label = "Вертикальные вкладки", Group = "Навигация", DefaultChord = "ctrl+shift+e" },

        new() { Action = "quickcommands", Label = "Быстрые команды", Group = "Инструменты", DefaultChord = "ctrl+k" },
        new() { Action = "splitview", Label = "Разделённый экран", Group = "Инструменты", DefaultChord = "ctrl+shift+x" },
        new() { Action = "myflow", Label = "Заметки «Мой поток»", Group = "Инструменты", DefaultChord = "ctrl+shift+m" },
        new() { Action = "videospeed", Label = "Скорость видео", Group = "Инструменты", DefaultChord = "ctrl+shift+u" },
        new() { Action = "pip", Label = "Мини-плеер", Group = "Инструменты", DefaultChord = "ctrl+shift+p" },
        new() { Action = "readaloud", Label = "Читать вслух", Group = "Инструменты", DefaultChord = "ctrl+shift+o" },
        new() { Action = "bookmark", Label = "Добавить или убрать закладку", Group = "Страница", DefaultChord = "ctrl+d" },
        new() { Action = "togglebookmarks", Label = "Панель закладок", Group = "Страница", DefaultChord = "ctrl+shift+b" },
        new() { Action = "readlater", Label = "Читать позже", Group = "Страница", DefaultChord = "ctrl+shift+l" },
        new() { Action = "reader", Label = "Режим чтения", Group = "Страница", DefaultChord = "ctrl+alt+r" },
        new() { Action = "savepage", Label = "Сохранить страницу", Group = "Страница", DefaultChord = "ctrl+s" },
        new() { Action = "print", Label = "Печать", Group = "Страница", DefaultChord = "ctrl+p" },
        new() { Action = "screenshot", Label = "Снимок страницы", Group = "Страница", DefaultChord = "ctrl+shift+s" },
        new() { Action = "regionshot", Label = "Снимок области", Group = "Страница", DefaultChord = "ctrl+shift+4" },
        new() { Action = "zoomin", Label = "Увеличить масштаб", Group = "Страница", DefaultChord = "ctrl+plus" },
        new() { Action = "zoomout", Label = "Уменьшить масштаб", Group = "Страница", DefaultChord = "ctrl+minus" },
        new() { Action = "zoomreset", Label = "Сбросить масштаб", Group = "Страница", DefaultChord = "ctrl+0" },
        new() { Action = "fullscreen", Label = "Полноэкранный режим", Group = "Окно", DefaultChord = "f11" },
        new() { Action = "cleardata", Label = "Очистить данные", Group = "Приватность", DefaultChord = "ctrl+shift+delete" }
    };

    private static readonly HashSet<string> KnownActions = new(Definitions.Select(d => d.Action), StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> SpecialKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "tab", "delete", "backspace", "enter", "escape", "space", "plus", "minus",
        "pageup", "pagedown", "home", "end", "insert", "arrowup", "arrowdown", "arrowleft", "arrowright"
    };

    public static bool IsKnownAction(string? action) => KnownActions.Contains((action ?? "").Trim());

    public static string NormalizeAction(string? action)
    {
        var a = (action ?? "").Trim().ToLowerInvariant();
        return KnownActions.Contains(a) ? a : "";
    }

    private static bool IsFunctionKey(string key) =>
        key.Length >= 2 && key[0] == 'f' && int.TryParse(key[1..], out var n) && n >= 1 && n <= 24;

    /// <summary>Нормализует сочетание в канонический вид: ctrl+alt+shift+key (нижний регистр).</summary>
    public static string NormalizeChord(string? raw)
    {
        var s = (raw ?? "").Trim().ToLowerInvariant();
        if (s.Length == 0) return "";
        var parts = s.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return "";
        bool ctrl = false, alt = false, shift = false;
        string key = "";
        foreach (var p in parts)
        {
            switch (p)
            {
                case "ctrl":
                case "control":
                    ctrl = true;
                    break;
                case "alt":
                    alt = true;
                    break;
                case "shift":
                    shift = true;
                    break;
                case "meta":
                case "win":
                    // Windows-клавиша не используется в горячих клавишах браузера.
                    return "";
                default:
                    if (p.Length == 1 && ((p[0] >= 'a' && p[0] <= 'z') || (p[0] >= '0' && p[0] <= '9'))) { key = p; break; }
                    if (p is "=" or "+") { key = "plus"; break; }
                    if (p is "-" or "_") { key = "minus"; break; }
                    if (p is "esc") { key = "escape"; break; }
                    if (p is "del") { key = "delete"; break; }
                    if (p is "return") { key = "enter"; break; }
                    if (p is "up") { key = "arrowup"; break; }
                    if (p is "down") { key = "arrowdown"; break; }
                    if (p is "left") { key = "arrowleft"; break; }
                    if (p is "right") { key = "arrowright"; break; }
                    if (SpecialKeys.Contains(p) || IsFunctionKey(p)) { key = p; break; }
                    return "";
            }
        }
        if (key.Length == 0) return "";
        // Без модификатора допустимы только функциональные клавиши (F1–F24),
        // чтобы случайно не перехватить обычный ввод текста.
        if (!ctrl && !alt && !shift && !IsFunctionKey(key)) return "";
        var mods = new List<string>(3);
        if (ctrl) mods.Add("ctrl");
        if (alt) mods.Add("alt");
        if (shift) mods.Add("shift");
        mods.Add(key);
        return string.Join("+", mods);
    }

    public static string FormatChord(string? chord)
    {
        var c = NormalizeChord(chord);
        if (c.Length == 0) return "не задано";
        var parts = c.Split('+');
        for (var i = 0; i < parts.Length; i++)
        {
            parts[i] = parts[i] switch
            {
                "ctrl" => "Ctrl",
                "alt" => "Alt",
                "shift" => "Shift",
                "plus" => "+",
                "minus" => "-",
                "delete" => "Delete",
                "tab" => "Tab",
                "space" => "Space",
                "escape" => "Esc",
                "pageup" => "PageUp",
                "pagedown" => "PageDown",
                "arrowup" => "↑",
                "arrowdown" => "↓",
                "arrowleft" => "←",
                "arrowright" => "→",
                _ => parts[i].Length == 1 ? parts[i].ToUpperInvariant() : char.ToUpperInvariant(parts[i][0]) + parts[i][1..]
            };
        }
        return string.Join("+", parts);
    }

    public static Dictionary<string, string> SanitizeOverrides(Dictionary<string, string>? raw)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (raw == null) return result;
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in raw)
        {
            var action = NormalizeAction(kv.Key);
            if (action.Length == 0 || result.ContainsKey(action)) continue;
            var chord = NormalizeChord(kv.Value);
            // Пустая строка — осознанно отключённое сочетание.
            if (chord.Length > 0 && !used.Add(chord)) continue;
            result[action] = chord;
            if (result.Count >= Definitions.Count) break;
        }
        return result;
    }

    public static Dictionary<string, string> ParseOverrides(JsonElement obj)
    {
        var raw = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (obj.ValueKind != JsonValueKind.Object) return raw;
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.String)
                raw[prop.Name] = prop.Value.GetString() ?? "";
        }
        return SanitizeOverrides(raw);
    }

    public static Dictionary<string, string> EffectiveActionChords(Dictionary<string, string>? overrides)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in Definitions) map[d.Action] = d.DefaultChord;
        if (overrides != null)
        {
            foreach (var kv in overrides)
            {
                var action = NormalizeAction(kv.Key);
                if (action.Length == 0) continue;
                var chord = NormalizeChord(kv.Value);
                map[action] = chord;
            }
        }
        return map;
    }

    public static Dictionary<string, string> BuildChordMap(Dictionary<string, string>? overrides)
    {
        var actionChords = EffectiveActionChords(overrides);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Сначала значения по умолчанию, затем переопределения — они имеют приоритет.
        foreach (var d in Definitions)
        {
            var chord = d.DefaultChord;
            if (overrides != null && overrides.TryGetValue(d.Action, out var raw)) chord = NormalizeChord(raw);
            if (chord.Length == 0) continue;
            if (overrides != null && overrides.TryGetValue(d.Action, out _)) continue;
            result[chord] = d.Action;
        }
        foreach (var d in Definitions)
        {
            if (overrides == null || !overrides.TryGetValue(d.Action, out var raw)) continue;
            var chord = NormalizeChord(raw);
            if (chord.Length > 0) result[chord] = d.Action;
        }
        return result;
    }

    public static string? ResolveAction(Dictionary<string, string>? overrides, string? chord)
    {
        var c = NormalizeChord(chord);
        if (c.Length == 0) return null;
        return BuildChordMap(overrides).TryGetValue(c, out var action) ? action : null;
    }

    public static string BuildJsMap(Dictionary<string, string>? overrides)
    {
        var map = BuildChordMap(overrides);
        // В JS-карте ключи — сочетания, значения — действия.
        return JsonSerializer.Serialize(map);
    }

    public static string DefaultChordFor(string action)
    {
        var a = NormalizeAction(action);
        return Definitions.FirstOrDefault(d => string.Equals(d.Action, a, StringComparison.OrdinalIgnoreCase))?.DefaultChord ?? "";
    }
}
