namespace Astra.Services;

/// <summary>
/// Небольшой страничный скрипт для новых функций (Орбита, Комета, «Где я остановился»,
/// Режим миссии, Радар изменений). Собирается только из включённых функций: выключенная
/// функция не попадает в документ и не занимает память. Работает только в верхнем
/// документе http/https, внутренние страницы ASTRA пропускает. Весь интерфейс живёт
/// в закрытом Shadow DOM, поэтому сайт не может прочитать названия вкладок, цель миссии
/// или сохранённый текст и не может перехватить стили оверлеев.
/// </summary>
public static class FeatureScripts
{
    /// <summary>Проверка занятости страницы для Кометы (выполняется хостом напрямую, без глобальных функций сайта).</summary>
    public const string CometBusyScript = """
(function () {
  try {
    var nodes = document.querySelectorAll("input, textarea, select, [contenteditable='true'], [contenteditable='']");
    for (var i = 0; i < nodes.length; i++) {
      var n = nodes[i];
      if (n.disabled || n.readOnly) continue;
      var tag = n.tagName.toLowerCase(), type = (n.getAttribute("type") || "").toLowerCase();
      if (tag === "input") {
        if (type === "checkbox" || type === "radio") { if (n.checked) return true; }
        else if (type !== "hidden" && type !== "button" && type !== "submit" && type !== "reset" && type !== "file") { if ((n.value || "").trim()) return true; }
      } else if (tag === "textarea") { if ((n.value || "").trim()) return true; }
      else if (tag === "select") { if (n.selectedIndex > 0) return true; }
      else if (n.getAttribute && n.getAttribute("contenteditable") !== null) { if ((n.textContent || "").trim()) return true; }
    }
    var media = document.querySelectorAll("audio, video");
    for (var j = 0; j < media.length; j++) {
      if (!media[j].paused && !media[j].ended && media[j].currentTime > 0.05) return true;
    }
  } catch (_) { return true; }
  return false;
})()
""";

    private const string RadarExtractTemplate = """
(function (sel) {
  try {
    var node = document.querySelector(sel);
    if (!node) return JSON.stringify({ found: false, text: "" });
    var text = ((node.innerText || node.textContent || "") + "").replace(/\s+/g, " ").trim();
    return JSON.stringify({ found: true, text: text.slice(0, 4000) });
  } catch (e) {
    return JSON.stringify({ found: false, text: "" });
  }
})(__SEL__)
""";

    public static string BuildRadarExtractScript(string selectorJson) =>
        RadarExtractTemplate.Replace("__SEL__", selectorJson);

    public static string Build(FeatureFlags flags, string token, string inboxName)
    {
        if (!flags.AnyPageScript) return "";
        var js = new System.Text.StringBuilder(16 * 1024);
        js.Append(CoreStart
            .Replace("__ASTRA_FEAT_TOKEN__", System.Text.Json.JsonSerializer.Serialize(token ?? ""))
            .Replace("__ASTRA_INBOX__", System.Text.Json.JsonSerializer.Serialize(inboxName ?? "")));
        js.Append("\nvar FLAGS = {orbit:").Append(flags.Orbit ? "true" : "false")
          .Append(", comet:").Append(flags.Comet ? "true" : "false")
          .Append(", reading:").Append(flags.ContinueReading ? "true" : "false")
          .Append(", mission:").Append(flags.MissionMode ? "true" : "false")
          .Append(", radar:").Append(flags.ChangeRadar ? "true" : "false")
          .Append(", peek:").Append(flags.Peek ? "true" : "false")
          .Append(", eraser:").Append(flags.Eraser ? "true" : "false")
          .Append(", sticker:").Append(flags.Sticker ? "true" : "false").Append("};\n");
        if (flags.Orbit) js.Append(OrbitJs);
        if (flags.Comet) js.Append(CometJs);
        if (flags.ContinueReading) js.Append(ReadingJs);
        if (flags.MissionMode) js.Append(MissionJs);
        if (flags.ChangeRadar) js.Append(RadarJs);
        if (flags.Peek) js.Append(PeekJs);
        if (flags.Eraser) js.Append(EraserJs);
        if (flags.Sticker) js.Append(StickerJs);
        js.Append(CommonEnd);
        return js.ToString();
    }

    private const string CoreStart = """
(function () {
  "use strict";
  try {
    if (window.top !== window) return;
    var h = (location.hostname || "").toLowerCase();
    if (h === "astra.newtab") return;
    var pr = location.protocol;
    if (pr !== "http:" && pr !== "https:") return;
    var FEAT_TOKEN = __ASTRA_FEAT_TOKEN__;
    var FEAT_INBOX = __ASTRA_INBOX__;
    // Снимаем ссылку на postMessage до скриптов страницы: сайт не сможет подменить её и перехватить секрет.
    var postRaw = window.chrome.webview && window.chrome.webview.postMessage
      ? window.chrome.webview.postMessage.bind(window.chrome.webview) : null;
    // Маркер для диагностики. Не блокирует повторный запуск: при включении новой
    // функции хост досылает на страницу скрипт только с недостающими функциями.
    window.__astraFeat = (window.__astraFeat || 0) + 1;
  } catch (_) { return; }

  function post(type, extra) {
    try {
      if (!postRaw) return;
      var m = { rb: "feat", type: type, tok: FEAT_TOKEN };
      if (extra) for (var k in extra) { if (Object.prototype.hasOwnProperty.call(extra, k)) m[k] = extra[k]; }
      postRaw(m);
    } catch (_) {}
  }
  function el(tag, cls, parent) {
    var e = document.createElement(tag);
    if (cls) e.className = cls;
    if (parent && parent.appendChild) parent.appendChild(e);
    return e;
  }
  function rm(node) { try { if (node && node.parentNode) node.parentNode.removeChild(node); } catch (_) {} }
  function isOurs(t) {
    try {
      if (!t) return false;
      if (t.id === "astra-fx-host") return true;
      if (!fxHost) return false;
      return !!(t.closest && t.closest("#astra-fx-host"));
    } catch (_) { return false; }
  }
  var fxHost = null, fxRoot = null;
  var CSS_TEXT = `
  .astra-fx { font-family: "Segoe UI Variable Text", "Segoe UI", system-ui, sans-serif; box-sizing: border-box; color: #f0ede6; }
  .astra-fx *, .astra-fx *::before, .astra-fx *::after { box-sizing: border-box; }
  @keyframes astraFxIn { from { opacity: 0; } to { opacity: 1; } }
  @keyframes astraFxPop { from { opacity: 0; transform: scale(.86); } to { opacity: 1; transform: scale(1); } }
  @media (prefers-reduced-motion: reduce) { .astra-fx, .astra-fx * { animation: none !important; transition: none !important; } }
  #astra-fx-orbit { position: fixed; inset: 0; pointer-events: none; animation: astraFxIn 140ms ease both; }
  #astra-fx-orbit .o-dot { position: absolute; width: 8px; height: 8px; margin: -4px 0 0 -4px; border-radius: 50%; background: #c7a76b; box-shadow: 0 0 0 4px rgba(199,167,107,.22); }
  #astra-fx-orbit .o-item { position: absolute; width: 78px; height: 78px; margin: -39px 0 0 -39px; border-radius: 50%; border: 1px solid rgba(199,167,107,.45); background: rgba(20,19,16,.96); box-shadow: 0 8px 24px rgba(0,0,0,.45); cursor: pointer; pointer-events: auto; padding: 5px 6px 4px 6px; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 2px; color: #f0ede6; text-align: center; overflow: hidden; animation: astraFxPop 160ms ease both; transition: transform 150ms ease, opacity 150ms ease, border-color 150ms ease, background-color 150ms ease; font-family: inherit; }
  #astra-fx-orbit .o-item:hover { transform: scale(1.09); border-color: #c7a76b; background: rgba(34,31,25,.98); }
  #astra-fx-orbit .o-letter { font-size: 19px; line-height: 20px; font-weight: 600; color: #c7a76b; }
  #astra-fx-orbit .o-title { font-size: 9.5px; line-height: 11px; max-height: 22px; overflow: hidden; display: -webkit-box; -webkit-line-clamp: 2; -webkit-box-orient: vertical; word-break: break-word; color: #d8d4cb; }
  #astra-fx-orbit .o-host { font-size: 8.5px; line-height: 10px; max-width: 66px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; color: #918b80; }
  #astra-fx-comet { position: fixed; top: 14px; right: 14px; width: 312px; max-width: calc(100vw - 28px); padding: 12px 13px; border-radius: 13px; border: 1px solid rgba(199,167,107,.45); background: rgba(22,21,18,.97); box-shadow: 0 10px 30px rgba(0,0,0,.45); animation: astraFxIn 160ms ease both; pointer-events: auto; }
  #astra-fx-comet .c-row { display: flex; align-items: center; gap: 10px; }
  #astra-fx-comet .c-txt { flex: 1; font-size: 12.5px; line-height: 17px; color: #f0ede6; }
  #astra-fx-comet .c-sub { display: block; margin-top: 2px; font-size: 10.5px; color: #918b80; }
  #astra-fx-comet .c-btn { flex: none; border: 1px solid rgba(199,167,107,.6); border-radius: 8px; background: rgba(199,167,107,.16); color: #e6c98a; font: 600 12px "Segoe UI Variable Text","Segoe UI",sans-serif; padding: 7px 11px; cursor: pointer; transition: transform 140ms ease, background-color 140ms ease; }
  #astra-fx-comet .c-btn:hover { background: rgba(199,167,107,.28); transform: translateY(-1px); }
  #astra-fx-read-btn { position: fixed; left: 18px; bottom: 18px; display: inline-flex; align-items: center; gap: 8px; border: 1px solid rgba(199,167,107,.5); border-radius: 999px; background: rgba(22,21,18,.95); color: #e6c98a; font: 600 12px "Segoe UI Variable Text","Segoe UI",sans-serif; padding: 9px 14px; cursor: pointer; box-shadow: 0 8px 22px rgba(0,0,0,.4); animation: astraFxIn 160ms ease both; transition: transform 140ms ease, background-color 140ms ease; pointer-events: auto; }
  #astra-fx-read-btn:hover { background: rgba(38,34,27,.98); transform: translateY(-1px); }
  #astra-fx-read-btn .r-dot { width: 7px; height: 7px; border-radius: 50%; background: #c7a76b; }
  .astra-fx-highlight { outline: 2px solid #c7a76b !important; outline-offset: 5px !important; border-radius: 5px !important; background-color: rgba(199,167,107,.16) !important; transition: background-color 180ms ease, outline-color 180ms ease, opacity 180ms ease !important; }
  .astra-fx-highlight-fade { background-color: rgba(199,167,107,0) !important; outline-color: rgba(199,167,107,0) !important; }
  #astra-fx-mission { position: fixed; top: 12px; left: 50%; transform: translateX(-50%); display: flex; align-items: center; gap: 10px; max-width: min(520px, 88vw); padding: 8px 13px; border-radius: 999px; border: 1px solid rgba(199,167,107,.45); background: rgba(20,19,16,.96); color: #f0ede6; font: 12px "Segoe UI Variable Text","Segoe UI",sans-serif; box-shadow: 0 8px 22px rgba(0,0,0,.4); animation: astraFxIn 160ms ease both; pointer-events: none; }
  #astra-fx-mission .m-goal { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; max-width: 300px; }
  #astra-fx-mission .m-time { flex: none; font-weight: 600; color: #e6c98a; font-variant-numeric: tabular-nums; }
  #astra-fx-mission .m-dot { flex: none; width: 7px; height: 7px; border-radius: 50%; background: #c7a76b; }
  #astra-fx-radar-box { position: fixed; z-index: 1; pointer-events: none; border: 2px solid #c7a76b; background: rgba(199,167,107,.14); border-radius: 4px; box-shadow: 0 0 0 1px rgba(0,0,0,.35); display: none; }
  #astra-fx-radar-hint { position: fixed; top: 14px; left: 50%; transform: translateX(-50%); padding: 8px 13px; border-radius: 999px; border: 1px solid rgba(199,167,107,.5); background: rgba(20,19,16,.97); color: #e6c98a; font: 600 12px "Segoe UI Variable Text","Segoe UI",sans-serif; box-shadow: 0 8px 22px rgba(0,0,0,.4); pointer-events: none; animation: astraFxIn 140ms ease both; }
  #astra-fx-er-box { position: fixed; pointer-events: none; border: 2px solid #c7a76b; background: rgba(199,167,107,.14); border-radius: 4px; box-shadow: 0 0 0 1px rgba(0,0,0,.35); display: none; }
  #astra-fx-er-hint { position: fixed; top: 14px; left: 50%; transform: translateX(-50%); max-width: calc(100vw - 28px); padding: 8px 13px; border-radius: 999px; border: 1px solid rgba(199,167,107,.5); background: rgba(20,19,16,.97); color: #e6c98a; font: 600 12px "Segoe UI Variable Text","Segoe UI",sans-serif; box-shadow: 0 8px 22px rgba(0,0,0,.4); pointer-events: none; animation: astraFxIn 140ms ease both; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; display: none; }
  #astra-fx-er-bar { position: fixed; left: 50%; bottom: 22px; transform: translateX(-50%); display: flex; align-items: center; gap: 10px; max-width: min(520px, calc(100vw - 28px)); padding: 9px 10px 9px 14px; border-radius: 12px; border: 1px solid rgba(199,167,107,.5); background: rgba(22,21,18,.97); color: #f0ede6; font: 12px "Segoe UI Variable Text","Segoe UI",sans-serif; box-shadow: 0 10px 28px rgba(0,0,0,.45); pointer-events: auto; animation: astraFxIn 150ms ease both; }
  #astra-fx-er-bar .er-txt { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  #astra-fx-er-bar .er-btn { flex: none; border: 1px solid rgba(199,167,107,.6); border-radius: 8px; background: rgba(199,167,107,.16); color: #e6c98a; font: 600 12px "Segoe UI Variable Text","Segoe UI",sans-serif; padding: 6px 10px; cursor: pointer; }
  #astra-fx-er-bar .er-btn:hover { background: rgba(199,167,107,.28); }
  #astra-fx-er-bar .er-x { flex: none; width: 24px; height: 24px; border: 0; border-radius: 6px; background: transparent; color: #918b80; font: 16px/1 "Segoe UI",sans-serif; cursor: pointer; padding: 0; }
  #astra-fx-er-bar .er-x:hover { color: #f0ede6; background: rgba(255,255,255,.06); }
  #astra-fx-sticker { position: fixed; right: 18px; bottom: 18px; width: 286px; max-width: calc(100vw - 36px); padding: 12px 12px 10px 12px; border-radius: 12px; background: #f6e7b0; color: #2a261c; border: 1px solid rgba(120,96,35,.35); box-shadow: 0 12px 30px rgba(0,0,0,.35); pointer-events: auto; animation: astraFxIn 150ms ease both; }
  #astra-fx-sticker .st-head { display: flex; align-items: center; gap: 8px; margin-bottom: 8px; }
  #astra-fx-sticker .st-title { font-weight: 700; font-size: 11px; color: #6a5520; text-transform: uppercase; letter-spacing: .05em; }
  #astra-fx-sticker .st-host { flex: 1; min-width: 0; font-size: 10.5px; color: #8a743c; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  #astra-fx-sticker .st-status { flex: none; font-size: 10px; color: #8a743c; }
  #astra-fx-sticker .st-x { flex: none; width: 22px; height: 22px; border: 0; border-radius: 6px; background: transparent; color: #7d6a35; font: 16px/1 "Segoe UI",sans-serif; cursor: pointer; padding: 0; }
  #astra-fx-sticker .st-x:hover { background: rgba(90,74,30,.12); color: #2a261c; }
  #astra-fx-sticker .st-text { display: block; width: 100%; min-height: 108px; max-height: 320px; resize: vertical; border: 0; outline: 0; background: transparent; color: #2a261c; font: 13px/18px "Segoe UI Variable Text","Segoe UI",sans-serif; padding: 0; box-sizing: border-box; }
  #astra-fx-sticker .st-text::placeholder { color: #9a864e; }
  #astra-fx-sticker .st-foot { display: flex; justify-content: flex-end; margin-top: 8px; }
  #astra-fx-sticker .st-del { border: 0; border-radius: 7px; background: rgba(120,90,30,.12); color: #6b5322; font: 600 11.5px "Segoe UI Variable Text","Segoe UI",sans-serif; padding: 5px 9px; cursor: pointer; }
  #astra-fx-sticker .st-del:hover { background: rgba(120,90,30,.22); }
  `;
  function fx() {
    try {
      if (fxRoot) return fxRoot;
      // Свой закрытый Shadow DOM у каждого поколения скрипта: корень не хранится на window,
      // поэтому скрипты сайта не могут прочитать оверлеи или подменить их.
      fxHost = document.createElement("div");
      fxHost.id = "astra-fx-host";
      fxHost.setAttribute("data-astra-fx", "1");
      fxHost.style.cssText = "all:initial;position:fixed;left:0;top:0;width:0;height:0;pointer-events:none;z-index:2147483647;";
      (document.documentElement || document.body).appendChild(fxHost);
      try { fxRoot = fxHost.attachShadow ? fxHost.attachShadow({ mode: "closed" }) : fxHost; }
      catch (_) { fxRoot = fxHost; }
      if (fxRoot && fxRoot.appendChild) {
        var st = document.createElement("style");
        st.textContent = CSS_TEXT;
        fxRoot.appendChild(st);
      }
    } catch (_) {}
    return fxRoot;
  }

""";

    private const string OrbitJs = """
  /* ── Орбита: правая кнопка 300 мс → 6 последних вкладок вокруг курсора ── */
  var orb = { down: false, timer: 0, sx: 0, sy: 0, lx: 0, ly: 0, active: false, root: null, centers: [], suppressUntil: 0 };
  function orbClearTimer() { if (orb.timer) { clearTimeout(orb.timer); orb.timer = 0; } }
  function orbClose() {
    orb.active = false;
    try { window.__astraOrbitActive = false; } catch (_) {}
    var r = orb.root; orb.root = null; orb.centers = [];
    rm(r);
  }
  function orbPlace(x, y, items) {
    var sh = fx();
    if (!sh) return;
    if (orb.root) rm(orb.root);
    var R = 118, pad = 46;
    var cx = Math.max(R + pad, Math.min(window.innerWidth - R - pad, x));
    var cy = Math.max(R + pad, Math.min(window.innerHeight - R - pad, y));
    var root = el("div", "astra-fx", sh);
    root.id = "astra-fx-orbit";
    orb.root = root; orb.centers = [];
    var dot = el("div", "o-dot", root); dot.style.left = cx + "px"; dot.style.top = cy + "px";
    var n = Math.min(6, items.length);
    for (var i = 0; i < n; i++) {
      var it = items[i] || {};
      var ang = (-90 + i * (360 / n)) * Math.PI / 180;
      var px = cx + Math.cos(ang) * R, py = cy + Math.sin(ang) * R;
      var b = el("button", "o-item", root);
      b.type = "button";
      b.style.left = px + "px"; b.style.top = py + "px";
      b.style.animationDelay = (i * 12) + "ms";
      var host = String(it.host || "").replace(/^www\./i, "");
      var letter = (it.title || host || "?").trim().charAt(0).toUpperCase() || "?";
      el("span", "o-letter", b).textContent = letter;
      el("span", "o-title", b).textContent = (it.title || "Без названия").trim();
      el("span", "o-host", b).textContent = host;
      b.title = (it.title || "") + (host ? " — " + host : "");
      orb.centers.push({ id: String(it.id || ""), x: px, y: py });
    }
  }
  function orbStart() {
    orb.timer = 0;
    if (!orb.down) return;
    orb.active = true;
    try { window.__astraOrbitActive = true; } catch (_) {}
    post("orbitShow", { x: orb.lx, y: orb.ly });
  }
  function orbHost(d) {
    if (d.type === "orbitItems") {
      if (!orb.active) return;
      if (!d.items || !d.items.length) { orbClose(); orb.suppressUntil = performance.now() + 350; return; }
      orbPlace(Number(d.x) || orb.lx, Number(d.y) || orb.ly, d.items);
    }
  }
  try {
    window.addEventListener("mousedown", function (e) {
      if (!FLAGS.orbit) return;
      if (e.button !== 2 || e.isTrusted === false) return;
      if (isOurs(e.target)) return;
      orb.down = true; orb.sx = orb.lx = e.clientX; orb.sy = orb.ly = e.clientY; orb.active = false;
      orbClearTimer();
      orb.timer = setTimeout(orbStart, 300);
    }, true);
    window.addEventListener("mousemove", function (e) {
      if (!FLAGS.orbit) return;
      if (e.buttons & 2) { orb.lx = e.clientX; orb.ly = e.clientY; }
      if (orb.down && !orb.active && (Math.abs(e.clientX - orb.sx) > 9 || Math.abs(e.clientY - orb.sy) > 9)) {
        orb.down = false; orbClearTimer();
      }
    }, true);
    window.addEventListener("mouseup", function (e) {
      if (e.button !== 2) return;
      if (orb.active) {
        var hit = null, best = 48 * 48;
        for (var i = 0; i < orb.centers.length; i++) {
          var c = orb.centers[i], dx = e.clientX - c.x, dy = e.clientY - c.y, d2 = dx * dx + dy * dy;
          if (d2 <= best) { best = d2; hit = c; }
        }
        orb.suppressUntil = performance.now() + 400;
        orb.down = false; orbClearTimer();
        orbClose();
        if (hit) post("orbitPick", { id: hit.id });
        try { e.preventDefault(); e.stopPropagation(); } catch (_) {}
        return;
      }
      orb.down = false; orbClearTimer();
    }, true);
    window.addEventListener("contextmenu", function (e) {
      if (orb.active || performance.now() < orb.suppressUntil) {
        try { e.preventDefault(); e.stopPropagation(); } catch (_) {}
      }
    }, true);
    window.addEventListener("keydown", function (e) {
      if (orb.active && e.key === "Escape") {
        orb.down = false; orbClearTimer(); orb.suppressUntil = performance.now() + 300; orbClose();
        try { e.preventDefault(); e.stopPropagation(); } catch (_) {}
      }
    }, true);
  } catch (_) {}

""";

    private const string CometJs = """
  /* ── Комета: предупреждение за 30 секунд и кнопка «Оставить» ── */
  var comet = { active: false, bar: null, timer: 0, lastActivityPost: 0, until: 0 };
  function cometHide() {
    if (comet.timer) { clearInterval(comet.timer); comet.timer = 0; }
    rm(comet.bar); comet.bar = null;
  }
  function cometWarn(sec) {
    var sh = fx();
    if (!sh) return;
    cometHide();
    comet.until = performance.now() + Math.max(1, sec) * 1000;
    var bar = el("div", "astra-fx", sh);
    bar.id = "astra-fx-comet";
    var row = el("div", "c-row", bar);
    var txt = el("div", "c-txt", row);
    var head = document.createTextNode("Комета закроется через " + sec + " с");
    txt.appendChild(head);
    var sub = el("span", "c-sub", txt);
    sub.textContent = "Временная вкладка: история и сессия не сохраняются";
    var btn = el("button", "c-btn", row); btn.type = "button"; btn.textContent = "Оставить";
    function tick() {
      var left = Math.max(0, Math.ceil((comet.until - performance.now()) / 1000));
      head.nodeValue = left > 0 ? "Комета закроется через " + left + " с" : "Закрываем вкладку…";
      if (left <= 0 && comet.timer) { clearInterval(comet.timer); comet.timer = 0; }
    }
    btn.addEventListener("click", function (e) {
      e.preventDefault(); e.stopPropagation();
      post("cometKeep", {}); cometHide();
    }, true);
    comet.bar = bar;
    tick();
    comet.timer = setInterval(tick, 250);
  }
  function cometActivity(e) {
    if (!comet.active) return;
    // Только настоящие действия пользователя: синтетические события скриптов сайта не продлевают жизнь.
    if (e && e.isTrusted === false) return;
    var t = performance.now();
    if (t - comet.lastActivityPost < 4000) return;
    comet.lastActivityPost = t;
    post("cometActivity", {});
  }
  try {
    ["pointerdown", "keydown", "wheel", "touchstart"].forEach(function (ev) {
      window.addEventListener(ev, cometActivity, { capture: true, passive: true });
    });
    window.addEventListener("scroll", cometActivity, { capture: true, passive: true });
  } catch (_) {}

""";

    private const string ReadingJs = """
  /* ── Где я остановился: верхний видимый абзац длинной статьи и «Продолжить чтение» ── */
  var rd = { saved: null, btn: null, sendTimer: 0, lastSig: "", hlTimer: 0, cache: null, cacheAt: 0, cacheHref: "" };
  function rdClean(s) { return (s || "").replace(/\s+/g, " ").trim(); }
  function rdCollect() {
    var out = [], sy = window.scrollY || 0;
    var all = document.querySelectorAll("p, h2, h3, li, blockquote");
    for (var i = 0; i < all.length; i++) {
      var n = all[i];
      if (isOurs(n)) continue;
      if (n.closest && n.closest("nav, header, footer, aside, form, [aria-hidden='true'], script, style, noscript")) continue;
      var raw = n.textContent || "";
      if (raw.trim().length < 40) continue;
      var r = n.getBoundingClientRect();
      if (r.width < 40 || r.height < 8) continue;
      // Храним координаты относительно документа: при следующей прокрутке
      // не нужно заново обходить DOM и вызывать layout на каждом абзаце.
      out.push({ el: n, raw: raw, top: r.top + sy, bottom: r.bottom + sy });
    }
    return out;
  }
  function rdNodes() {
    var now = performance.now ? performance.now() : Date.now();
    var href = location.href || "";
    if (rd.cache && rd.cacheHref === href && now - rd.cacheAt < 4000 && rd.cache.length) {
      var alive = true;
      for (var j = 0; j < rd.cache.length; j += 16) {
        if (!rd.cache[j].el.isConnected) { alive = false; break; }
      }
      if (alive) return rd.cache;
    }
    var out = rdCollect();
    rd.cache = out; rd.cacheAt = now; rd.cacheHref = href;
    return out;
  }
  function rdQualifies(nodes) {
    try {
      if (window.scrollY < 160 && document.documentElement.scrollHeight < window.innerHeight * 1.8) return false;
      if (nodes.length < 4) return false;
      var len = 0;
      for (var i = 0; i < nodes.length; i++) {
        len += nodes[i].raw.length;
        if (len >= 2200) return true;
      }
      return false;
    } catch (_) { return false; }
  }
  function rdTop(nodes) {
    var vh = window.innerHeight || 800, sy = window.scrollY || 0;
    for (var i = 0; i < nodes.length; i++) {
      var top = nodes[i].top - sy, bottom = nodes[i].bottom - sy;
      if (bottom > 84 && top < vh * 0.62) return i;
    }
    return nodes.length ? 0 : -1;
  }
  function rdSend(force) {
    try {
      var nodes = rdNodes();
      if (!rdQualifies(nodes)) return;
      var idx = rdTop(nodes);
      if (idx < 0) return;
      var text = rdClean(nodes[idx].raw).slice(0, 180);
      var sig = idx + "|" + text.slice(0, 48) + "|" + Math.round(window.scrollY / 400);
      if (!force && sig === rd.lastSig) return;
      rd.lastSig = sig;
      post("readingPos", { paragraphIndex: idx, paragraphText: text, scrollY: Math.round(window.scrollY) });
    } catch (_) {}
  }
  function rdSchedule(ms) {
    if (!FLAGS.reading) return;
    if (rd.sendTimer) clearTimeout(rd.sendTimer);
    rd.sendTimer = setTimeout(function () { rd.sendTimer = 0; rdSend(false); }, ms || 800);
  }
  function rdHideBtn() { rm(rd.btn); rd.btn = null; }
  function rdShowBtn() {
    var sh = fx();
    if (!sh || rd.btn) return;
    var b = el("button", "astra-fx", sh);
    b.id = "astra-fx-read-btn"; b.type = "button";
    el("span", "r-dot", b);
    var t = document.createElement("span"); t.textContent = "Продолжить чтение"; b.appendChild(t);
    var snippet = rd.saved && rd.saved.paragraphText ? ("«" + String(rd.saved.paragraphText).slice(0, 70) + "…»") : "";
    b.title = "Вернуться к тому месту, где вы остановились" + (snippet ? ": " + snippet : "");
    b.addEventListener("click", function (e) {
      e.preventDefault(); e.stopPropagation();
      rdContinue();
    }, true);
    rd.btn = b;
  }
  function rdFindParagraph(nodes) {
    var s = rd.saved || {};
    var want = String(s.paragraphText || "").slice(0, 36);
    if (want) {
      for (var i = 0; i < nodes.length; i++) if (rdClean(nodes[i].raw).indexOf(want) >= 0) return nodes[i].el;
    }
    var idx = Math.max(0, Math.min(nodes.length - 1, Number(s.paragraphIndex) || 0));
    return nodes.length ? nodes[idx].el : null;
  }
  function rdContinue() {
    try {
      var nodes = rdNodes();
      var target = rdFindParagraph(nodes);
      var reduce = false;
      try { reduce = window.matchMedia("(prefers-reduced-motion: reduce)").matches; } catch (_) {}
      if (target) {
        var top = target.getBoundingClientRect().top + window.scrollY - Math.min(150, window.innerHeight * 0.18);
        try { window.scrollTo({ top: Math.max(0, top), behavior: reduce ? "auto" : "smooth" }); } catch (_) { window.scrollTo(0, Math.max(0, top)); }
        if (rd.hlTimer) clearTimeout(rd.hlTimer);
        var prev = document.querySelectorAll(".astra-fx-highlight");
        for (var i = 0; i < prev.length; i++) prev[i].classList.remove("astra-fx-highlight", "astra-fx-highlight-fade");
        target.classList.add("astra-fx-highlight");
        rd.hlTimer = setTimeout(function () {
          try {
            target.classList.add("astra-fx-highlight-fade");
            setTimeout(function () { try { target.classList.remove("astra-fx-highlight", "astra-fx-highlight-fade"); } catch (_) {} }, 200);
          } catch (_) {}
          rd.hlTimer = 0;
        }, 1800);
      } else if (rd.saved && rd.saved.scrollY > 0) {
        try { window.scrollTo({ top: rd.saved.scrollY, behavior: reduce ? "auto" : "smooth" }); } catch (_) { window.scrollTo(0, rd.saved.scrollY); }
      }
      rdHideBtn();
      post("readingContinued", {});
    } catch (_) {}
  }
  function rdHost(d) {
    if (d.type === "readingSaved") {
      if (d.saved) {
        rd.saved = { paragraphIndex: Number(d.paragraphIndex) || 0, paragraphText: String(d.paragraphText || ""), scrollY: Number(d.scrollY) || 0, url: String(d.url || location.href) };
        var ok = false;
        try { ok = String(d.url || "").replace(/#.*$/, "") === location.href.replace(/#.*$/, ""); } catch (_) {}
        if (ok && rd.saved.paragraphText) rdShowBtn(); else rdHideBtn();
      } else { rd.saved = null; rdHideBtn(); }
    }
  }
  try {
    window.addEventListener("scroll", function () { rdSchedule(800); }, { capture: true, passive: true });
    window.addEventListener("resize", function () { rd.cache = null; }, { passive: true });
    window.addEventListener("pagehide", function () { if (rd.lastSig) rdSend(true); }, true);
    window.addEventListener("beforeunload", function () { if (rd.lastSig) rdSend(true); }, true);
  } catch (_) {}

""";

    private const string MissionJs = """
  /* ── Режим миссии: цель и остаток времени на сайтах из списка ── */
  var ms = { box: null, timer: 0, deadline: 0, goal: "" };
  function msHide() {
    if (ms.timer) { clearInterval(ms.timer); ms.timer = 0; }
    rm(ms.box); ms.box = null;
  }
  function msFmt(sec) {
    sec = Math.max(0, Math.round(sec));
    var h = Math.floor(sec / 3600), m = Math.floor((sec % 3600) / 60), s = sec % 60;
    function p(n) { return n < 10 ? "0" + n : String(n); }
    return h > 0 ? (h + ":" + p(m) + ":" + p(s)) : (p(m) + ":" + p(s));
  }
  function msTick() {
    if (!ms.box) return;
    var left = Math.max(0, (ms.deadline - performance.now()) / 1000);
    var te = ms.box.querySelector(".m-time");
    if (te) te.textContent = left > 0 ? msFmt(left) : "время вышло";
  }
  function msShow(goal, remainingSec) {
    var sh = fx();
    if (!sh) return;
    msHide();
    ms.goal = String(goal || "Цель");
    ms.deadline = performance.now() + Math.max(0, Number(remainingSec) || 0) * 1000;
    var box = el("div", "astra-fx", sh);
    box.id = "astra-fx-mission";
    el("span", "m-dot", box);
    var g = el("span", "m-goal", box); g.textContent = "Цель: " + ms.goal;
    el("span", "m-time", box);
    ms.box = box;
    msTick();
    ms.timer = setInterval(msTick, 1000);
  }
  function msHost(d) {
    if (d.type === "missionState") {
      if (!d.active) { msHide(); return; }
      msShow(d.goal, d.remainingSec);
    } else if (d.type === "missionClear") {
      msHide();
    }
  }

""";

    private const string RadarJs = """
  /* ── Радар изменений: выбор блока на странице и извлечение текста для проверки ── */
  var rp = { active: false, box: null, hint: null, target: null, interval: 1, onMove: null, onClick: null, onKey: null, prevCursor: "" };
  function rpEsc(s) {
    try { if (window.CSS && CSS.escape) return CSS.escape(s); } catch (_) {}
    return String(s).replace(/([^a-zA-Z0-9_-])/g, "\\\\$1");
  }
  function rpSelector(node) {
    try {
      if (!(node instanceof Element)) return "";
      if (node.id) {
        var idSel = "#" + rpEsc(node.id);
        try { if (document.querySelectorAll(idSel).length === 1) return idSel; } catch (_) {}
      }
      var parts = [], cur = node, guard = 0;
      while (cur && cur.nodeType === 1 && cur !== document.documentElement && cur !== document.body && guard++ < 24) {
        var tag = cur.tagName.toLowerCase(), part = tag;
        if (cur.id) { part = "#" + rpEsc(cur.id); parts.unshift(part); break; }
        var cls = ((cur.getAttribute && cur.getAttribute("class")) || "").trim().split(/\s+/).filter(function (c) { return c && c.indexOf("astra-fx") !== 0 && c.length < 40; }).slice(0, 2);
        if (cls.length) part += "." + cls.map(rpEsc).join(".");
        var parent = cur.parentElement;
        if (parent) {
          var same = [], sibs = parent.children;
          for (var i = 0; i < sibs.length; i++) if (sibs[i].tagName === cur.tagName) same.push(sibs[i]);
          if (same.length > 1) part += ":nth-of-type(" + (same.indexOf(cur) + 1) + ")";
        }
        parts.unshift(part);
        var candidate = parts.join(" > ");
        try { if (document.querySelectorAll(candidate).length === 1) return candidate; } catch (_) {}
        cur = cur.parentElement;
      }
      var sel = parts.join(" > ");
      return sel || node.tagName.toLowerCase();
    } catch (_) { return ""; }
  }
  function rpRect(node) {
    if (!rp.box) return;
    if (!node || isOurs(node)) { rp.box.style.display = "none"; return; }
    var r = node.getBoundingClientRect();
    if (r.width < 1 || r.height < 1) { rp.box.style.display = "none"; return; }
    rp.box.style.display = "block";
    rp.box.style.transform = "translate(" + Math.round(r.left) + "px," + Math.round(r.top) + "px)";
    rp.box.style.width = Math.round(r.width) + "px";
    rp.box.style.height = Math.round(r.height) + "px";
  }
  function rpStop() {
    if (!rp.active) return;
    rp.active = false;
    try { if (rp.box) rm(rp.box); } catch (_) {}
    try { if (rp.hint) rm(rp.hint); } catch (_) {}
    rp.box = null; rp.hint = null;
    try { document.removeEventListener("mousemove", rp.onMove, true); } catch (_) {}
    try { document.removeEventListener("click", rp.onClick, true); } catch (_) {}
    try { document.removeEventListener("keydown", rp.onKey, true); } catch (_) {}
    try { document.documentElement.style.cursor = rp.prevCursor || ""; } catch (_) {}
  }
  function rpStart(interval) {
    var sh = fx();
    if (!sh) return;
    rpStop();
    rp.active = true; rp.interval = Number(interval) || 1;
    rp.prevCursor = document.documentElement.style.cursor || "";
    document.documentElement.style.cursor = "crosshair";
    var box = el("div", "", sh);
    box.id = "astra-fx-radar-box"; box.style.display = "none";
    rp.box = box;
    var hint = el("div", "astra-fx", sh);
    hint.id = "astra-fx-radar-hint";
    hint.textContent = "Кликните по блоку, чтобы следить за изменениями · Esc — отмена";
    rp.hint = hint;
    rp.onMove = function (e) {
      if (!rp.active) return;
      var t = document.elementFromPoint(e.clientX, e.clientY);
      if (!t || isOurs(t)) return;
      rp.target = t; rpRect(t);
    };
    rp.onClick = function (e) {
      if (!rp.active) return;
      var t = e.target;
      if (isOurs(t)) return;
      e.preventDefault(); e.stopPropagation(); e.stopImmediatePropagation();
      var node = rp.target && !isOurs(rp.target) ? rp.target : t;
      var selector = rpSelector(node);
      var text = "";
      try { text = ((node.innerText || node.textContent || "") + "").replace(/\s+/g, " ").trim().slice(0, 500); } catch (_) {}
      var label = (text || selector).slice(0, 72);
      rpStop();
      post("radarPicked", { selector: selector, text: text, label: label, interval: rp.interval });
    };
    rp.onKey = function (e) {
      if (!rp.active) return;
      if (e.key === "Escape") {
        e.preventDefault(); e.stopPropagation(); e.stopImmediatePropagation();
        rpStop(); post("radarPickCancel", {});
      }
    };
    document.addEventListener("mousemove", rp.onMove, true);
    document.addEventListener("click", rp.onClick, true);
    document.addEventListener("keydown", rp.onKey, true);
  }
""";

    private const string PeekJs = """
  /* ── Подглядывание: Shift+клик по ссылке → плавающее окно в ASTRA ── */
  window.addEventListener("click", function (e) {
    if (!FLAGS.peek) return;
    if (!e.shiftKey || e.altKey || e.ctrlKey || e.metaKey || e.button !== 0) return;
    if (e.isTrusted === false) return;
    if (isOurs(e.target)) return;
    var a = null;
    try {
      var path = e.composedPath ? e.composedPath() : [e.target];
      for (var i = 0; i < path.length && i < 12; i++) {
        var n = path[i];
        if (n && n.nodeType === 1 && n.tagName && n.tagName.toLowerCase() === "a" && n.href) { a = n; break; }
      }
      if (!a && e.target && e.target.closest) a = e.target.closest("a[href]");
    } catch (_) {}
    if (!a) return;
    var href = "";
    try { href = String(a.href || ""); } catch (_) {}
    if (!/^https?:\/\//i.test(href) || href.length > 8192) return;
    e.preventDefault(); e.stopPropagation(); e.stopImmediatePropagation();
    var t = "";
    try { t = String(a.getAttribute("title") || a.textContent || "").replace(/\s+/g, " ").trim().slice(0, 160); } catch (_) {}
    post("peekOpen", { url: href, title: t });
  }, true);
""";

    private const string EraserJs = """
  /* ── Ластик: клик по элементу скрывает его, правило запоминается для сайта ── */
  var er = { active: false, rules: [], box: null, hint: null, bar: null, style: null, inline: new Map() };
  function erValidSel(s) {
    return typeof s === "string" && s.length > 0 && s.length <= 512 && !/[{};\u0000-\u001f\u007f]/.test(s);
  }
  function erCssEsc(s) {
    try { if (window.CSS && CSS.escape) return CSS.escape(s); } catch (_) {}
    return String(s).replace(/[^a-zA-Z0-9_-]/g, "\\$&");
  }
  function erSelector(node) {
    try {
      if (!node || node.nodeType !== 1) return "";
      if (node === document.documentElement || node === document.body) return "";
      var parts = [];
      var cur = node, depth = 0;
      while (cur && cur.nodeType === 1 && depth++ < 32) {
        if (cur.id) {
          var idSel = "#" + erCssEsc(cur.id);
          try {
            if (document.querySelectorAll(idSel).length === 1) { parts.unshift(idSel); break; }
          } catch (_) {}
        }
        var tag = String(cur.tagName || "").toLowerCase();
        if (!/^[a-z][a-z0-9-]*$/.test(tag)) return "";
        var part = tag;
        if (cur !== document.body && cur !== document.documentElement) {
          var parent = cur.parentElement;
          if (parent) {
            var sibs = parent.children, same = 0, idx = 0;
            for (var i = 0; i < sibs.length; i++) {
              if (sibs[i].tagName === cur.tagName) { same++; if (sibs[i] === cur) idx = same; }
            }
            if (same > 1) part += ":nth-of-type(" + idx + ")";
          }
        }
        parts.unshift(part);
        if (cur === document.body || cur === document.documentElement) break;
        cur = cur.parentElement;
      }
      var sel = parts.join(" > ");
      if (!sel || sel.length > 512) return "";
      try {
        var found = document.querySelectorAll(sel);
        for (var j = 0; j < found.length; j++) if (found[j] === node) return sel;
      } catch (_) {}
      return "";
    } catch (_) { return ""; }
  }
  function erRestoreInline() {
    try {
      er.inline.forEach(function (prev, node) {
        try {
          if (prev.val) node.style.setProperty("display", prev.val, prev.prio);
          else node.style.removeProperty("display");
        } catch (_) {}
      });
    } catch (_) {}
    try { er.inline.clear(); } catch (_) {}
  }
  function erApplyStyle() {
    try {
      if (!er.rules.length) {
        if (er.style && er.style.parentNode) er.style.parentNode.removeChild(er.style);
        er.style = null;
      } else {
        if (!er.style) {
          er.style = document.createElement("style");
          er.style.setAttribute("data-astra-eraser", "1");
          (document.head || document.documentElement).appendChild(er.style);
        }
        var css = "";
        for (var k = 0; k < er.rules.length; k++) {
          if (erValidSel(er.rules[k])) css += er.rules[k] + " { display: none !important; }\n";
        }
        er.style.textContent = css;
      }
    } catch (_) {}
    // Дублируем скрытие инлайн-стилем: работает даже если сайт запрещает <style> через CSP.
    erRestoreInline();
    for (var i = 0; i < er.rules.length; i++) {
      var r = er.rules[i];
      if (!erValidSel(r)) continue;
      try {
        var nodes = document.querySelectorAll(r);
        for (var n = 0; n < nodes.length; n++) {
          var node = nodes[n];
          if (!node || node.nodeType !== 1 || !node.style || isOurs(node)) continue;
          if (er.inline.has(node)) continue;
          er.inline.set(node, { val: node.style.getPropertyValue("display"), prio: node.style.getPropertyPriority("display") });
          node.style.setProperty("display", "none", "important");
        }
      } catch (_) {}
    }
  }
  function erSetRules(arr) {
    er.rules = [];
    if (arr && arr.length) {
      for (var i = 0; i < arr.length && er.rules.length < 300; i++) {
        var s = arr[i];
        if (erValidSel(s) && er.rules.indexOf(s) < 0) er.rules.push(s);
      }
    }
    erApplyStyle();
  }
  function erEnsureOverlay() {
    var sh = fx();
    if (!sh) return null;
    if (!er.box || !er.box.isConnected) {
      er.box = el("div", "astra-fx", sh); er.box.id = "astra-fx-er-box";
    }
    if (!er.hint || !er.hint.isConnected) {
      er.hint = el("div", "astra-fx", sh); er.hint.id = "astra-fx-er-hint";
    }
    return sh;
  }
  function erHideBar() {
    var b = er.bar; er.bar = null;
    rm(b);
  }
  function erShowBar(selector, label) {
    erHideBar();
    var sh = fx();
    if (!sh) return;
    var bar = el("div", "astra-fx", sh);
    bar.id = "astra-fx-er-bar";
    var txt = el("span", "er-txt", bar);
    txt.textContent = "Скрыто: " + (label || "элемент");
    var undo = el("button", "er-btn", bar);
    undo.type = "button"; undo.textContent = "Отменить";
    var x = el("button", "er-x", bar);
    x.type = "button"; x.textContent = "×"; x.title = "Закрыть";
    undo.addEventListener("click", function (e) {
      e.preventDefault(); e.stopPropagation();
      var idx = er.rules.indexOf(selector);
      if (idx >= 0) er.rules.splice(idx, 1);
      erApplyStyle();
      erHideBar();
      post("eraserUndo", { selector: selector });
    });
    x.addEventListener("click", function (e) {
      e.preventDefault(); e.stopPropagation();
      erHideBar();
    });
    er.bar = bar;
  }
  function erStart() {
    if (!FLAGS.eraser) return;
    if (er.active) return;
    var sh = erEnsureOverlay();
    if (!sh) return;
    er.active = true;
    try { er.hint.textContent = "Ластик: кликните по элементу, чтобы скрыть · Esc — отмена"; er.hint.style.display = "block"; } catch (_) {}
    try { if (er.box) er.box.style.display = "none"; } catch (_) {}
  }
  function erStop() {
    er.active = false;
    try { if (er.box) er.box.style.display = "none"; } catch (_) {}
    try { if (er.hint) er.hint.style.display = "none"; } catch (_) {}
  }
  function erDisable() {
    erStop();
    erHideBar();
    er.rules = [];
    erRestoreInline();
    try { if (er.style && er.style.parentNode) er.style.parentNode.removeChild(er.style); } catch (_) {}
    er.style = null;
  }
  function erHost(d) {
    if (!d) return;
    if (d.type === "eraserRules") erSetRules(d.rules || []);
    else if (d.type === "eraserPick") erStart();
  }
  try {
    window.addEventListener("mousemove", function (e) {
      if (!er.active || !FLAGS.eraser) return;
      var t = e.target;
      if (isOurs(t) || !t || t.nodeType !== 1) { try { if (er.box) er.box.style.display = "none"; } catch (_) {} return; }
      if (t === document.documentElement || t === document.body) { try { if (er.box) er.box.style.display = "none"; } catch (_) {} return; }
      try {
        var r = t.getBoundingClientRect();
        if (er.box) {
          er.box.style.left = r.left + "px"; er.box.style.top = r.top + "px";
          er.box.style.width = Math.max(1, r.width) + "px"; er.box.style.height = Math.max(1, r.height) + "px";
          er.box.style.display = "block";
        }
      } catch (_) {}
    }, true);
    window.addEventListener("click", function (e) {
      if (!er.active || !FLAGS.eraser) return;
      if (isOurs(e.target) || e.button !== 0) return;
      if (e.isTrusted === false) return;
      var t = e.target;
      if (!t || t.nodeType !== 1) { if (!t || !t.parentElement) return; t = t.parentElement; }
      if (!t || t === document.documentElement || t === document.body) return;
      e.preventDefault(); e.stopPropagation(); e.stopImmediatePropagation();
      var sel = erSelector(t);
      if (!sel) { try { if (er.hint) er.hint.textContent = "Не удалось определить элемент — выберите другой"; } catch (_) {} return; }
      var label = "";
      try { label = String(t.getAttribute("aria-label") || t.innerText || t.textContent || t.tagName || "").replace(/\s+/g, " ").trim().slice(0, 60); } catch (_) {}
      erStop();
      if (er.rules.indexOf(sel) < 0) er.rules.push(sel);
      erApplyStyle();
      erShowBar(sel, label);
      post("eraserHide", { selector: sel, label: label });
    }, true);
    window.addEventListener("keydown", function (e) {
      if (!er.active) return;
      if (e.key === "Escape") {
        e.preventDefault(); e.stopPropagation(); e.stopImmediatePropagation();
        erStop();
      }
    }, true);
  } catch (_) {}
""";

    private const string StickerJs = """
  /* ── Стикеры: заметка, привязанная к URL страницы ── */
  var st = { text: "", visible: false, root: null, ta: null, status: null, host: null, timer: 0 };
  function stHostLabel() {
    try { return String(location.hostname || location.host || "").replace(/^www\./i, ""); } catch (_) { return ""; }
  }
  function stBuild() {
    try {
      if (st.root && st.root.isConnected) return st.root;
      var sh = fx();
      if (!sh) return null;
      var root = el("div", "astra-fx", sh);
      root.id = "astra-fx-sticker";
      var head = el("div", "st-head", root);
      el("span", "st-title", head).textContent = "Стикер";
      st.host = el("span", "st-host", head);
      st.host.textContent = stHostLabel();
      st.status = el("span", "st-status", head);
      var x = el("button", "st-x", head);
      x.type = "button"; x.textContent = "×"; x.title = "Скрыть стикер";
      x.addEventListener("click", function (e) { e.preventDefault(); e.stopPropagation(); stHide(); });
      var ta = el("textarea", "st-text", root);
      ta.maxLength = 4000; ta.placeholder = "Заметка к этой странице…"; ta.spellcheck = false;
      st.ta = ta;
      var foot = el("div", "st-foot", root);
      var del = el("button", "st-del", foot);
      del.type = "button"; del.textContent = "Удалить стикер";
      del.addEventListener("click", function (e) { e.preventDefault(); e.stopPropagation(); stClearAndSave(); });
      ta.addEventListener("input", function () {
        st.text = ta.value;
        stScheduleSave();
      });
      root.addEventListener("keydown", function (e) { e.stopPropagation(); });
      root.addEventListener("keyup", function (e) { e.stopPropagation(); });
      root.addEventListener("keypress", function (e) { e.stopPropagation(); });
      root.addEventListener("input", function (e) { e.stopPropagation(); });
      root.addEventListener("mousedown", function (e) { e.stopPropagation(); });
      root.addEventListener("click", function (e) { e.stopPropagation(); });
      root.style.display = "none";
      st.root = root;
      return root;
    } catch (_) { return null; }
  }
  function stShow(focus) {
    var root = stBuild();
    if (!root) return;
    try {
      if (st.host) st.host.textContent = stHostLabel();
      root.style.display = "block";
      st.visible = true;
    } catch (_) {}
    if (focus && st.ta) {
      try {
        st.ta.focus();
        var n = st.ta.value.length;
        st.ta.setSelectionRange(n, n);
      } catch (_) {}
    }
  }
  function stHide() {
    if (st.timer) { clearTimeout(st.timer); st.timer = 0; }
    try { if (st.root) st.root.style.display = "none"; } catch (_) {}
    st.visible = false;
  }
  function stScheduleSave() {
    if (!FLAGS.sticker) return;
    if (st.timer) clearTimeout(st.timer);
    try { if (st.status) st.status.textContent = "…"; } catch (_) {}
    st.timer = setTimeout(function () {
      st.timer = 0;
      stSaveNow();
    }, 550);
  }
  function stSaveNow() {
    if (!FLAGS.sticker) return;
    var text = "";
    try { text = st.ta ? st.ta.value : st.text; } catch (_) {}
    st.text = text;
    post("stickerSave", { text: text });
    try { if (st.status) st.status.textContent = "Сохранено"; } catch (_) {}
  }
  function stClearAndSave() {
    if (st.timer) { clearTimeout(st.timer); st.timer = 0; }
    try { if (st.ta) st.ta.value = ""; } catch (_) {}
    st.text = "";
    stHide();
    if (FLAGS.sticker) post("stickerSave", { text: "" });
  }
  function stSetText(text) {
    if (typeof text !== "string") text = "";
    if (text.length > 4000) text = text.slice(0, 4000);
    if (st.timer) { clearTimeout(st.timer); st.timer = 0; }
    st.text = text;
    if (!text.trim()) {
      if (st.ta) { try { st.ta.value = ""; } catch (_) {} }
      if (st.status) { try { st.status.textContent = ""; } catch (_) {} }
      stHide();
      return;
    }
    stBuild();
    if (st.ta) { try { st.ta.value = text; } catch (_) {} }
    if (st.status) { try { st.status.textContent = ""; } catch (_) {} }
    stShow(false);
  }
  function stDisable() {
    if (st.timer) { clearTimeout(st.timer); st.timer = 0; }
    try { rm(st.root); } catch (_) {}
    st.root = null; st.ta = null; st.status = null; st.host = null;
    st.text = ""; st.visible = false;
  }
  function stHost(d) {
    if (!d) return;
    if (d.type === "stickerState") stSetText(d.text || "");
    else if (d.type === "stickerEdit") {
      if (!st.visible) stSetText(d.text || "");
      stShow(true);
    }
  }
""";

    private const string CommonEnd = """
  function onHostMessage(d) {
    if (!d || d.__astraFeat !== true) return;
    try {
      var t = d.type;
      if (t === "featuresOff") {
        // Хост выключил функции: убираем всё нарисованное и замораживаем обработчики до pageFlags.
        FLAGS.orbit = false; FLAGS.comet = false; FLAGS.reading = false; FLAGS.mission = false; FLAGS.radar = false; FLAGS.peek = false; FLAGS.eraser = false; FLAGS.sticker = false;
        try { if (typeof erDisable === "function") erDisable(); } catch (_) {}
        try { if (typeof stDisable === "function") stDisable(); } catch (_) {}
        try { if (typeof orbClose === "function") { orb.down = false; orb.active = false; orbClose(); } } catch (_) {}
        try { if (typeof cometHide === "function") { comet.active = false; cometHide(); } } catch (_) {}
        try { if (typeof rdHideBtn === "function") rdHideBtn(); } catch (_) {}
        try { if (typeof msHide === "function") msHide(); } catch (_) {}
        try { if (typeof rpStop === "function") rpStop(); } catch (_) {}
        return;
      }
      if (t === "pageFlags") {
        var f = d.flags || {};
        FLAGS.orbit = !!f.orbit; FLAGS.comet = !!f.comet; FLAGS.reading = !!f.continueReading; FLAGS.mission = !!f.missionMode; FLAGS.radar = !!f.changeRadar; FLAGS.peek = !!f.peek; FLAGS.eraser = !!f.eraser; FLAGS.sticker = !!f.sticker;
        if (!FLAGS.orbit) { try { orb.down = false; orb.active = false; orbClose(); } catch (_) {} }
        if (!FLAGS.comet) { try { comet.active = false; cometHide(); } catch (_) {} }
        if (!FLAGS.reading) { try { rdHideBtn(); } catch (_) {} }
        if (!FLAGS.mission) { try { msHide(); } catch (_) {} }
        if (!FLAGS.radar) { try { rpStop(); } catch (_) {} }
        if (!FLAGS.eraser) { try { if (typeof erDisable === "function") erDisable(); } catch (_) {} }
        if (!FLAGS.sticker) { try { if (typeof stDisable === "function") stDisable(); } catch (_) {} }
        return;
      }
      if (t === "orbitItems" && typeof orbHost === "function") orbHost(d);
      if (typeof cometHide === "function") {
        if (t === "cometState") { comet.active = !!d.active; if (!comet.active) cometHide(); }
        else if (t === "cometWarn") cometWarn(Number(d.secondsLeft) || 30);
        else if (t === "cometWarnHide") cometHide();
      }
      if (t === "readingSaved" && typeof rdHost === "function") rdHost(d);
      if (typeof msHost === "function" && (t === "missionState" || t === "missionClear")) msHost(d);
      if (typeof rpStart === "function" && t === "radarPick") rpStart(d.interval);
      else if (typeof rpStop === "function" && t === "radarPickCancel") rpStop();
      if (typeof erHost === "function") {
        if (t === "eraserRules") erHost(d);
        else if (t === "eraserPick") { try { erStart(); } catch (_) {} }
      }
      if (typeof stHost === "function" && (t === "stickerState" || t === "stickerEdit")) stHost(d);
    } catch (_) {}
  }
  try {
    // Скрытый почтовый ящик хоста: создаётся до скриптов страницы, свойство окна неизменяемое,
    // регистрация обработчика — только со знанием токена вкладки. Сайт не может ни читать
    // доставляемые сюда данные (цель миссии, вкладки Орбиты), ни подменить обработчик.
    var inbox = window[FEAT_INBOX];
    if (!inbox) {
      var inboxHandlers = [];
      inbox = Object.freeze({
        register: function (tok, fn) {
          if (tok === FEAT_TOKEN && typeof fn === "function") { inboxHandlers.push(fn); return true; }
          return false;
        },
        deliver: function (tok, msg) {
          if (tok !== FEAT_TOKEN) return;
          for (var i = 0; i < inboxHandlers.length; i++) { try { inboxHandlers[i](msg); } catch (_) {} }
        }
      });
      Object.defineProperty(window, FEAT_INBOX, { value: inbox, writable: false, configurable: false, enumerable: false });
    }
    if (inbox && typeof inbox.register === "function") inbox.register(FEAT_TOKEN, onHostMessage);
  } catch (_) {}
})();
""";
}
