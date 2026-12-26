using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Input;
using Astra.Services;

namespace Astra;

/// <summary>
/// Переназначаемые горячие клавиши: персональный документ-скрипт карты сочетаний для страниц,
/// обработка клавиш WPF-хромом и приём сообщений shortcut только от внедрённого скрипта вкладки.
/// </summary>
public partial class MainWindow
{
    private readonly SemaphoreSlim _shortcutScriptGate = new(1, 1);

    private const string ShortcutScriptTemplate = """
(function () {
  "use strict";
  var token = "__TOKEN__";
  var map = __MAP__;
  var post = null;
  try { post = window.chrome.webview.postMessage.bind(window.chrome.webview); } catch (_) {}
  var IS_TOP = false;
  try { IS_TOP = window.top === window; } catch (_) { IS_TOP = false; }
  function eventKey(e) {
    var code = e.code || "";
    if (code.indexOf("Key") === 0 && code.length === 4) return code.slice(3).toLowerCase();
    if (code.indexOf("Digit") === 0 && code.length === 6) return code.slice(5);
    if (code === "Equal" || code === "NumpadAdd") return "plus";
    if (code === "Minus" || code === "NumpadSubtract") return "minus";
    if (/^F([1-9]|1[0-9]|2[0-4])$/.test(code)) return code.toLowerCase();
    var k = (e.key || "").toLowerCase();
    if (k === "+" || k === "=") return "plus";
    if (k === "-" || k === "_") return "minus";
    if (k === " ") return "space";
    if (k === "esc") return "escape";
    if (k === "del") return "delete";
    return k;
  }
  function chordOf(e) {
    var k = eventKey(e);
    if (!k) return "";
    var parts = [];
    if (e.ctrlKey) parts.push("ctrl");
    if (e.altKey) parts.push("alt");
    if (e.shiftKey) parts.push("shift");
    parts.push(k);
    return parts.join("+");
  }
  function send(action) {
    if (!action || !post) return false;
    if (action === "pip") {
      // Мини-плеер запрашивается прямо из жеста клавиатуры: requestPictureInPicture требует активации пользователя.
      try {
        if (window.__astraPipWithToast) { window.__astraPipWithToast(); return true; }
      } catch (_) {}
    }
    try { post({ type: "shortcut", action: action, token: token }); return true; } catch (_) { return false; }
  }
  if (IS_TOP) {
    try {
      window.addEventListener("keydown", function (e) {
        if (!e.isTrusted) return;
        if (window.__astraRegionActive) return;
        try {
          var action = map[chordOf(e)] || "";
          // Старые резервные сочетания, если пользователь не назначил их явно.
          if (!action) {
            if ((e.key === "F2" || e.code === "F2") && !e.ctrlKey && !e.altKey && !e.metaKey && !e.shiftKey)
              action = "quickcommands";
            else if (e.ctrlKey && !e.altKey && !e.metaKey && !e.shiftKey && (e.key === "F5" || e.code === "F5"))
              action = "hardreload";
          }
          if (!action) return;
          e.preventDefault();
          e.stopPropagation();
          send(action);
        } catch (_) {}
      }, true);
    } catch (_) {}
  }
  try {
    window.__astraSetShortcutMap = function (next) {
      if (!next || typeof next !== "object") return;
      var clean = {};
      Object.keys(next).forEach(function (k) {
        if (typeof next[k] === "string" && next[k].length > 0 && next[k].length < 48) clean[String(k).toLowerCase()] = String(next[k]).toLowerCase();
      });
      map = clean;
    };
  } catch (_) {}
})();
""";

    private string ShortcutMapObject() => ShortcutCatalog.BuildJsMap(_settings.Shortcuts);

    private string BuildShortcutScript(BrowserTab tab)
    {
        if (string.IsNullOrEmpty(tab.ShortcutToken))
            tab.ShortcutToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        return ShortcutScriptTemplate
            .Replace("__TOKEN__", tab.ShortcutToken)
            .Replace("__MAP__", ShortcutMapObject());
    }

    private async Task InstallShortcutScriptAsync(BrowserTab tab)
    {
        if (tab == null || tab.IsClosed || !tab.CoreReady) return;
        await _shortcutScriptGate.WaitAsync();
        try
        {
            if (tab.IsClosed || !tab.CoreReady) return;
            if (!string.IsNullOrEmpty(tab.ShortcutScriptId))
            {
                var oldId = tab.ShortcutScriptId;
                tab.ShortcutScriptId = null;
                try { tab.Core.RemoveScriptToExecuteOnDocumentCreated(oldId); } catch { }
            }
            if (tab.IsClosed || !tab.CoreReady) return;
            tab.ShortcutScriptId = await tab.Core.AddScriptToExecuteOnDocumentCreatedAsync(BuildShortcutScript(tab));
        }
        catch (Exception ex)
        {
            App.Log("SHORTCUT CONFIG SCRIPT: " + ex.Message);
        }
        finally
        {
            _shortcutScriptGate.Release();
        }
    }

    private void PushShortcutsToAllTabs() => _ = PushShortcutsToAllTabsAsync();

    private async Task PushShortcutsToAllTabsAsync()
    {
        var update = "window.__astraSetShortcutMap && window.__astraSetShortcutMap(" + ShortcutMapObject() + ");";
        foreach (var t in _tabs.ToList())
        {
            if (t.IsClosed || !t.CoreReady) continue;
            await InstallShortcutScriptAsync(t);
            if (t.IsClosed || !t.CoreReady) continue;
            await ExecuteScriptSafe(t, update);
        }
    }

    private static string? WpfKeyToken(Key key)
    {
        if (key >= Key.A && key <= Key.Z) return ((char)('a' + (key - Key.A))).ToString();
        if (key >= Key.D0 && key <= Key.D9) return ((char)('0' + (key - Key.D0))).ToString();
        if (key >= Key.NumPad0 && key <= Key.NumPad9) return ((char)('0' + (key - Key.NumPad0))).ToString();
        var fNum = key switch
        {
            Key.F1 => 1, Key.F2 => 2, Key.F3 => 3, Key.F4 => 4, Key.F5 => 5, Key.F6 => 6,
            Key.F7 => 7, Key.F8 => 8, Key.F9 => 9, Key.F10 => 10, Key.F11 => 11, Key.F12 => 12,
            Key.F13 => 13, Key.F14 => 14, Key.F15 => 15, Key.F16 => 16, Key.F17 => 17, Key.F18 => 18,
            Key.F19 => 19, Key.F20 => 20, Key.F21 => 21, Key.F22 => 22, Key.F23 => 23, Key.F24 => 24,
            _ => 0
        };
        if (fNum > 0) return "f" + fNum;
        return key switch
        {
            Key.Tab => "tab",
            Key.Delete => "delete",
            Key.Back => "backspace",
            Key.Enter => "enter",
            Key.Escape => "escape",
            Key.Space => "space",
            Key.OemPlus or Key.Add => "plus",
            Key.OemMinus or Key.Subtract => "minus",
            Key.PageUp => "pageup",
            Key.PageDown => "pagedown",
            Key.Home => "home",
            Key.End => "end",
            Key.Insert => "insert",
            Key.Up => "arrowup",
            Key.Down => "arrowdown",
            Key.Left => "arrowleft",
            Key.Right => "arrowright",
            _ => null
        };
    }

    private static string ChordFromKeyEvent(KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Windows) != 0) return "";
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var token = WpfKeyToken(key);
        if (token == null) return "";
        var mods = Keyboard.Modifiers;
        var parts = new List<string>(4);
        if ((mods & ModifierKeys.Control) != 0) parts.Add("ctrl");
        if ((mods & ModifierKeys.Alt) != 0) parts.Add("alt");
        if ((mods & ModifierKeys.Shift) != 0) parts.Add("shift");
        parts.Add(token);
        var raw = string.Join("+", parts);
        return ShortcutCatalog.NormalizeChord(raw);
    }

    /// <summary>Обрабатывает сочетание по карте настроек (хром WPF). Возвращает true, если действие выполнено.</summary>
    private bool TryHandleShortcutKey(KeyEventArgs e)
    {
        var chord = ChordFromKeyEvent(e);
        if (chord.Length == 0) return false;
        var action = ShortcutCatalog.ResolveAction(_settings.Shortcuts, chord);
        if (action == null)
        {
            // Старые резервные сочетания для хрома, если пользователь не назначил их явно.
            var mods = Keyboard.Modifiers;
            if (e.Key == Key.F2 && mods == ModifierKeys.None) action = "quickcommands";
            else if (e.Key == Key.F5 && mods == ModifierKeys.Control) action = "hardreload";
        }
        if (string.IsNullOrEmpty(action) || !ShortcutCatalog.IsKnownAction(action)) return false;
        HandleShortcut(action);
        return true;
    }

    private static bool FixedTimeEquals(string a, string b)
    {
        var ba = System.Text.Encoding.UTF8.GetBytes(a);
        var bb = System.Text.Encoding.UTF8.GetBytes(b);
        return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    private void HandleShortcutWebMessage(BrowserTab tab, JsonElement root, string? source)
    {
        // Только персональный внедрённый скрипт этой вкладки (секрет лежит в замыкании и
        // недоступен скриптам страницы) и только верхний документ самой вкладки.
        if (string.IsNullOrEmpty(tab.ShortcutToken)) return;
        if (!root.TryGetProperty("token", out var tokEl) || tokEl.ValueKind != JsonValueKind.String) return;
        if (!FixedTimeEquals(tokEl.GetString() ?? "", tab.ShortcutToken)) return;
        var trusted = IsTrustedInternalSource(tab, source) ||
                      IsSamePageOrigin(tab, source) ||
                      (string.IsNullOrWhiteSpace(source) && !tab.IsNewTab && !tab.IsInternal && IsWebUrl(tab.Url));
        if (!trusted) return;
        if (!root.TryGetProperty("action", out var actEl) || actEl.ValueKind != JsonValueKind.String) return;
        var action = (actEl.GetString() ?? "").Trim().ToLowerInvariant();
        if (!ShortcutCatalog.IsKnownAction(action)) return;
        HandleShortcut(action);
    }
}
