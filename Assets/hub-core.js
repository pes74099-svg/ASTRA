/* ASTRA hub — общее ядро внутренних страниц (расширения, пароли, импорт). */
(function () {
  "use strict";

  var H = window.__AstraHub = {};
  var VIEWS = ["extensions", "passwords", "import"];
  var VIEW = "extensions";
  try { VIEW = new URLSearchParams(location.search).get("view") || "extensions"; } catch (e) {}
  if (VIEWS.indexOf(VIEW) < 0) VIEW = "extensions";
  H.VIEW = VIEW;
  H.HAS_HOST = !!(window.chrome && window.chrome.webview && window.chrome.webview.postMessage);

  var META = {
    extensions: { crumb: "Расширения", doc: "Расширения — ASTRA" },
    passwords: { crumb: "Пароли", doc: "Пароли — ASTRA" },
    import: { crumb: "Импорт данных", doc: "Импорт данных — ASTRA" }
  };

  H.S = {
    settings: { userscriptsEnabled: true, userscriptCookies: false, passwordAutofill: true, passwordSavePrompt: true },
    modal: null,
    preview: null,
    profiles: [],
    results: []
  };
  H.modules = {};
  H.modalBuilders = {};
  H.modalDismiss = null;
  H.modalSig = "";

  function $(id) { return document.getElementById(id); }
  H.$ = $;
  function hasOwn(o, k) { return Object.prototype.hasOwnProperty.call(o, k); }
  H.hasOwn = hasOwn;

  H.post = function (msg) {
    if (!H.HAS_HOST) return;
    try { window.chrome.webview.postMessage(msg); } catch (e) {}
  };
  H.act = function (action, extra) {
    var m = { type: "internalAction", action: action };
    if (extra) for (var k in extra) if (hasOwn(extra, k)) m[k] = extra[k];
    H.post(m);
  };

  // ── DOM helpers ────────────────────────────────────────────
  H.el = function (tag, cls, text) {
    var e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text !== undefined && text !== null) e.textContent = String(text);
    return e;
  };
  var el = H.el;

  var ICONS = {
    search: '<circle cx="11" cy="11" r="6.4"/><path d="M15.8 15.8 20.5 20.5"/>',
    x: '<path d="M6 6l12 12M18 6 6 18"/>',
    plus: '<path d="M12 5v14M5 12h14"/>',
    eye: '<path d="M2.5 12s3.5-6 9.5-6 9.5 6 9.5 6-3.5 6-9.5 6-9.5-6-9.5-6z"/><circle cx="12" cy="12" r="2.6"/>',
    eyeoff: '<path d="M4 4l16 16M9.9 6.2A9.6 9.6 0 0 1 12 6c6 0 9.5 6 9.5 6a16 16 0 0 1-2.7 3.4M6.1 7.5A16.4 16.4 0 0 0 2.5 12s3.5 6 9.5 6c1.2 0 2.3-.2 3.3-.6"/>',
    copy: '<rect x="8.5" y="8.5" width="11" height="11" rx="2"/><path d="M15.5 8.5V6a1.5 1.5 0 0 0-1.5-1.5H6A1.5 1.5 0 0 0 4.5 6v8A1.5 1.5 0 0 0 6 15.5h2.5"/>',
    edit: '<path d="M4 20l1-4.2L16.4 4.4a1.6 1.6 0 0 1 2.2 0l1 1a1.6 1.6 0 0 1 0 2.2L8.2 19 4 20z"/><path d="M14.5 6.3l3.2 3.2"/>',
    trash: '<path d="M4.5 7h15M9.5 7V4.8h5V7M6.5 7l.9 12.2h9.2L17.5 7M10 10.8v5M14 10.8v5"/>',
    refresh: '<path d="M19.5 12a7.5 7.5 0 1 1-2.2-5.3M19.5 4.5v4.6h-4.6"/>',
    puzzle: '<path d="M9.5 4.5a1.8 1.8 0 1 1 3.6 0V6h3.4a1 1 0 0 1 1 1v3.4h1.4a1.9 1.9 0 1 1 0 3.8h-1.4V18a1 1 0 0 1-1 1h-3.6v-1.4a1.8 1.8 0 1 0-3.6 0V19H6a1 1 0 0 1-1-1v-3.4h1.4a1.9 1.9 0 1 0 0-3.8H5V7a1 1 0 0 1 1-1h3.5z"/>',
    key: '<circle cx="8" cy="15.5" r="4"/><path d="M11 12.5 19.5 4M16.2 7.3l2.6 2.6M13.6 10l2 2"/>',
    history: '<path d="M3.8 12a8.2 8.2 0 1 0 2.4-5.8M3.8 4.5v3.6h3.6M12 7.5v5l3.1 1.9"/>',
    bookmark: '<path d="M7 3.8h10a1 1 0 0 1 1 1v15.4l-6-3.8-6 3.8V4.8a1 1 0 0 1 1-1z"/>',
    cookie: '<path d="M20 12.5A8 8 0 1 1 11.5 4a3.6 3.6 0 0 0 4.5 4.5 3.6 3.6 0 0 0 4 4z"/><circle cx="8.5" cy="10" r=".9" fill="currentColor" stroke="none"/><circle cx="11.5" cy="15" r=".9" fill="currentColor" stroke="none"/><circle cx="7.5" cy="14.2" r=".9" fill="currentColor" stroke="none"/>',
    wand: '<path d="M4 20 15.5 8.5M13.5 5.5l1-2 1 2 2 1-2 1-1 2-1-2-2-1zM18.5 13l.7-1.5.7 1.5 1.5.7-1.5.7-.7 1.5-.7-1.5-1.5-.7z"/>',
    down: '<path d="M6.5 9.5 12 15l5.5-5.5"/>',
    left: '<path d="M14.5 5.5 8 12l6.5 6.5"/>',
    right: '<path d="M9.5 5.5 16 12l-6.5 6.5"/>',
    info: '<circle cx="12" cy="12" r="8.5"/><path d="M12 11v5M12 7.8v.2"/>',
    lock: '<rect x="5" y="10.5" width="14" height="10" rx="2.2"/><path d="M8 10.5V7.8a4 4 0 0 1 8 0v2.7"/>',
    shield: '<path d="M12 3l7 2.6v5.6c0 4.3-2.8 7.4-7 9.1-4.2-1.7-7-4.8-7-9.1V5.6z"/>',
    file: '<path d="M7 3.5h7l4 4V20.5H7zM14 3.5v4h4"/>',
    clock: '<circle cx="12" cy="12" r="8.3"/><path d="M12 7.6V12l3 1.8"/>',
    link: '<path d="M10 14a4 4 0 0 0 5.7 0l3-3a4 4 0 0 0-5.7-5.7l-1.3 1.3M14 10a4 4 0 0 0-5.7 0l-3 3a4 4 0 0 0 5.7 5.7l1.3-1.3"/>',
    warn: '<path d="M12 4 21 19.5H3zM12 10v4.5M12 17.2v.2"/>',
    check: '<path d="M5 12.5l4.5 4.5L19 7.5"/>',
    user: '<circle cx="12" cy="8.5" r="3.5"/><path d="M5 19.5c.8-3.4 3.4-5.2 7-5.2s6.2 1.8 7 5.2"/>'
  };
  H.icon = function (name, cls) {
    var s = document.createElementNS("http://www.w3.org/2000/svg", "svg");
    s.setAttribute("viewBox", "0 0 24 24"); s.setAttribute("fill", "none"); s.setAttribute("stroke", "currentColor");
    s.setAttribute("stroke-width", "1.7"); s.setAttribute("stroke-linecap", "round"); s.setAttribute("stroke-linejoin", "round");
    s.setAttribute("aria-hidden", "true");
    if (cls) s.setAttribute("class", cls);
    s.innerHTML = ICONS[name] || "";
    return s;
  };
  H.iconBtn = function (name, title, cls, onClick) {
    var b = el("button", "ibtn" + (cls ? " " + cls : ""));
    b.type = "button"; b.title = title; b.setAttribute("aria-label", title);
    b.appendChild(H.icon(name));
    b.addEventListener("click", function (e) { e.stopPropagation(); onClick(b, e); });
    return b;
  };
  H.copyBtn = function (title, getter) {
    return H.iconBtn("copy", title, "", function () {
      var v = getter();
      if (v === null || v === undefined) return;
      H.copyText(String(v));
    });
  };
  H.letterOf = function (s) {
    var t = String(s || "").trim();
    if (!t) return "?";
    try { t = t.replace(/^https?:\/\//i, "").replace(/^www\./i, ""); } catch (e) {}
    return t.charAt(0).toUpperCase();
  };

  // ── formatting ────────────────────────────────────────────
  H.fmtBytes = function (n) {
    n = Number(n) || 0;
    if (n < 1024) return n + " Б";
    var u = ["КБ", "МБ", "ГБ"], i = -1;
    do { n /= 1024; i++; } while (n >= 1024 && i < u.length - 1);
    return n.toFixed(n >= 100 ? 0 : n >= 10 ? 1 : 2).replace(".", ",") + " " + u[i];
  };
  H.plural = function (n, one, few, many) {
    n = Math.abs(Number(n) || 0) % 100; var n1 = n % 10;
    if (n > 10 && n < 20) return many;
    if (n1 > 1 && n1 < 5) return few;
    if (n1 === 1) return one;
    return many;
  };
  H.pluralCount = function (n, one, few, many) {
    n = Number(n) || 0;
    return n.toLocaleString("ru-RU") + " " + H.plural(n, one, few, many);
  };
  H.fmtNum = function (n) { return (Number(n) || 0).toLocaleString("ru-RU"); };
  H.fmtDate = function (ms) {
    if (!ms) return "";
    try { var d = new Date(ms); return d.toLocaleDateString("ru-RU", { day: "numeric", month: "short", year: "numeric" }); } catch (e) { return ""; }
  };
  H.fmtDateTime = function (ms) {
    if (!ms) return "";
    try {
      var d = new Date(ms);
      return d.toLocaleDateString("ru-RU", { day: "numeric", month: "short", year: "numeric" }) + ", " +
        String(d.getHours()).padStart(2, "0") + ":" + String(d.getMinutes()).padStart(2, "0");
    } catch (e) { return ""; }
  };
  H.fmtAgo = function (ms) {
    if (!ms) return "";
    try {
      var d = new Date(ms), now = new Date();
      var diff = now.getTime() - d.getTime();
      if (diff < 0) return H.fmtDate(ms);
      if (diff < 60000) return "только что";
      if (diff < 3600000) return Math.floor(diff / 60000) + " мин назад";
      var time = String(d.getHours()).padStart(2, "0") + ":" + String(d.getMinutes()).padStart(2, "0");
      var dayStart = function (x) { return new Date(x.getFullYear(), x.getMonth(), x.getDate()).getTime(); };
      var days = Math.round((dayStart(now) - dayStart(d)) / 86400000);
      if (days === 0) return "сегодня, " + time;
      if (days === 1) return "вчера, " + time;
      return d.toLocaleDateString("ru-RU", { day: "numeric", month: "long" }) + (d.getFullYear() !== now.getFullYear() ? " " + d.getFullYear() : "");
    } catch (e) { return ""; }
  };
  H.hostOf = function (url) {
    try { return new URL(url).host; } catch (e) { return String(url || ""); }
  };
  H.shortUrl = function (url, max) {
    var s = String(url || "");
    max = max || 64;
    return s.length <= max ? s : s.slice(0, max - 1) + "…";
  };

  // ── toast / clipboard ─────────────────────────────────────
  var toastTimer = 0;
  H.showToast = function (text, kind) {
    var t = $("toast");
    if (!t) return;
    var isErr = kind === "error" || kind === "err";
    t.textContent = String(text || "");
    t.className = "toast on" + (isErr ? " err" : "");
    clearTimeout(toastTimer);
    toastTimer = setTimeout(function () { t.className = "toast" + (isErr ? " err" : ""); }, 3400);
  };
  H.copyText = function (text) {
    var value = String(text == null ? "" : text);
    var done = function (ok) { H.showToast(ok ? "Скопировано в буфер обмена" : "Не удалось скопировать"); };
    if (navigator.clipboard && navigator.clipboard.writeText) {
      return navigator.clipboard.writeText(value).then(function () { done(true); }, function () { done(legacyCopy(value)); });
    }
    done(legacyCopy(value));
    return Promise.resolve();
  };
  function legacyCopy(value) {
    try {
      var ta = document.createElement("textarea");
      ta.value = value;
      ta.setAttribute("readonly", "");
      ta.style.cssText = "position:fixed;left:-9999px;top:0;opacity:0;";
      (document.body || document.documentElement).appendChild(ta);
      ta.select();
      var ok = document.execCommand("copy");
      ta.remove();
      return ok;
    } catch (e) { return false; }
  }

  // ── toggles ───────────────────────────────────────────────
  H.renderToggles = function (container, defs) {
    if (!container) return;
    container.textContent = "";
    defs.forEach(function (d) {
      var on = !!H.S.settings[d.key];
      var card = el("div", "toggle-card");
      card.style.cursor = "pointer";
      var sw = el("button", "switch" + (on ? " on" : ""));
      sw.type = "button"; sw.setAttribute("role", "switch"); sw.setAttribute("aria-checked", on ? "true" : "false");
      sw.setAttribute("aria-label", d.label); sw.title = d.label;
      var txt = el("div", "toggle-text");
      txt.appendChild(el("div", "toggle-label", d.label));
      if (d.hint) txt.appendChild(el("div", "toggle-hint", d.hint));
      card.appendChild(sw); card.appendChild(txt);
      card.addEventListener("click", function () {
        H.act("setSetting", { key: d.key, value: !on });
      });
      container.appendChild(card);
    });
  };

  // ── modals ────────────────────────────────────────────────
  H.renderModals = function (force) {
    var root = $("modalRoot"), m = H.S.modal;
    var sig = m ? (m.type + ":" + (m.sig || "")) : "";
    if (!force && sig === H.modalSig) return;
    H.modalSig = sig;
    root.textContent = "";
    document.body.classList.toggle("modal-open", !!m);
    if (!m) return;

    var back = el("div", "modal-backdrop");
    back.addEventListener("mousedown", function (e) { if (e.target === back) H.closeModal(); });
    var card = el("div", "modal" + (m.wide ? " wide" : ""));
    card.setAttribute("role", "dialog"); card.setAttribute("aria-modal", "true");
    card.addEventListener("keydown", function (e) {
      if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) {
        var primary = card.querySelector("[data-primary]");
        if (primary && !primary.disabled) { e.preventDefault(); primary.click(); }
      }
    });
    var builder = H.modalBuilders[m.type];
    if (builder) {
      try { builder(card, m); }
      catch (err) {
        try { console.error("ASTRA hub modal:", err); } catch (x) {}
        card.appendChild(el("div", "form-err", "Ошибка интерфейса: " + ((err && err.message) || err)));
      }
    }
    back.appendChild(card);
    root.appendChild(back);
    setTimeout(function () {
      var first = card.querySelector("[data-autofocus]");
      if (first) {
        try { first.focus(); if (first.select && first.tagName !== "TEXTAREA") first.select(); } catch (e) {}
      } else {
        var primary = card.querySelector("[data-primary]");
        if (primary) { try { primary.focus(); } catch (e) {} }
      }
    }, 30);
  };
  H.openModal = function (m) {
    if (!m.sig) m.sig = Date.now() + ":" + Math.random().toString(36).slice(2, 7);
    H.S.modal = m;
    H.renderModals(true);
  };
  H.closeModal = function (opts) {
    var m = H.S.modal;
    if (!m) return;
    H.S.modal = null;
    H.renderModals(true);
    if (!(opts && opts.silent) && H.modalDismiss) {
      try { H.modalDismiss(m); } catch (e) {}
    }
  };
  H.confirmModal = function (title, text, confirmLabel, onConfirm, danger) {
    H.openModal({ type: "confirm", sig: Date.now() + ":confirm", title: title, text: text, confirmLabel: confirmLabel || "Подтвердить", onConfirm: onConfirm, danger: danger !== false });
  };
  H.modalBuilders.confirm = function (card, m) {
    card.appendChild(el("h2", "", m.title || "Подтверждение"));
    var p = el("div", "m-sub", m.text || ""); p.style.marginBottom = "6px";
    card.appendChild(p);
    var actions = el("div", "modal-actions");
    var cancel = el("button", "btn", "Отмена"); cancel.type = "button";
    cancel.addEventListener("click", function () { H.closeModal({ silent: true }); });
    var ok = el("button", "btn " + (m.danger ? "btn-danger" : "btn-primary"), m.confirmLabel || "Подтвердить"); ok.type = "button"; ok.setAttribute("data-primary", "");
    ok.addEventListener("click", function () {
      var fn = m.onConfirm;
      H.closeModal({ silent: true });
      try { if (fn) fn(); } catch (e) { H.showToast("Не удалось выполнить действие", "error"); }
    });
    actions.appendChild(cancel); actions.appendChild(ok);
    card.appendChild(actions);
  };

  // ── payload from host ─────────────────────────────────────
  window.__astraInternal = function (payload) {
    if (!payload || typeof payload !== "object") return;
    if (payload.view && payload.view !== VIEW) return;
    try {
      if (payload.settings && typeof payload.settings === "object") {
        for (var k in payload.settings) if (hasOwn(payload.settings, k)) H.S.settings[k] = !!payload.settings[k];
      }
      if (payload.toast && payload.toast.text) H.showToast(payload.toast.text, payload.toast.kind);
      var mod = H.modules[VIEW];
      if (mod && mod.onPayload) mod.onPayload(payload);
      if (mod && mod.renderToggles) mod.renderToggles();
      H.renderModals(false);
    } catch (err) {
      try { console.error("ASTRA hub payload:", err); } catch (x) {}
    }
  };

  H.register = function (view, mod) { H.modules[view] = mod; };

  document.addEventListener("keydown", function (e) {
    if (e.key === "Escape" && H.S.modal) { e.preventDefault(); H.closeModal(); return; }
    if ((e.ctrlKey || e.metaKey) && (e.key === "f" || e.key === "F") && !H.S.modal) {
      var map = { extensions: "catQ", passwords: "pwdQ" };
      var id = map[VIEW];
      if (id && $(id)) { e.preventDefault(); $(id).focus(); $(id).select && $(id).select(); }
    }
  });

  H.start = function () {
    $("crumb").textContent = META[VIEW].crumb;
    document.title = META[VIEW].doc;
    var sec = $("view-" + VIEW);
    if (sec) sec.classList.add("active");
    var mod = H.modules[VIEW];
    if (mod && mod.init) mod.init();
    if (mod && mod.renderToggles) mod.renderToggles();
    H.renderModals(true);
    if (H.HAS_HOST) H.post({ type: "internalReady", view: VIEW });
  };
})();
