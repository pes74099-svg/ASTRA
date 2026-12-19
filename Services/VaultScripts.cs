namespace Astra.Services;

/// <summary>
/// Внедряемый в страницы менеджер паролей ASTRA:
/// автозаполнение по сохранённым учётным записям, генератор пароля и предложение сохранить пароль после входа.
/// Интерфейс живёт в закрытом Shadow DOM и не смешивается со стилями сайта.
/// </summary>
public static class VaultScripts
{
    private const string Template = """
(function (SECRET) {
  "use strict";
  try {
    if (window.top !== window) return;
    if (location.protocol !== "http:" && location.protocol !== "https:") return;
    if (location.host === "astra.newtab") return;
    if (window.__astraVaultInit) return;
    if (!(window.chrome && window.chrome.webview && window.chrome.webview.postMessage)) return;
    window.__astraVaultInit = true;

    var post = function (m) { try { m.vk = SECRET; window.chrome.webview.postMessage(m); } catch (_) {} };
    var ACCENT = "#c7a76b";
    var host = document.createElement("div");
    host.id = "__astra-vault-host";
    host.setAttribute("aria-hidden", "true");
    host.style.cssText = "all:initial;position:fixed;left:0;top:0;width:0;height:0;z-index:2147483644;";
    var shadow = host.attachShadow({ mode: "closed" });
    var style = document.createElement("style");
    style.textContent = `
      :host { all: initial; }
      * { box-sizing: border-box; }
      .vp, .vs, .vt, .vk { font-family: "Segoe UI Variable Text", "Segoe UI", system-ui, sans-serif; -webkit-font-smoothing: antialiased; }
      .vp {
        position: fixed; width: 316px; max-width: calc(100vw - 16px); display: none; padding: 6px;
        background: #1b1916; color: #f0ede6; border: 1px solid #39352e; border-radius: 12px;
        box-shadow: 0 16px 44px rgba(0,0,0,.48), 0 1px 0 rgba(255,255,255,.03) inset;
        z-index: 2147483645; font-size: 13px; line-height: 1.35; animation: av-in 160ms cubic-bezier(.2,.8,.2,1);
      }
      @keyframes av-in { from { opacity: 0; transform: translateY(-4px) scale(.985); } to { opacity: 1; transform: none; } }
      @media (prefers-reduced-motion: reduce) { .vp { animation: none; } }
      .vhead { display: flex; align-items: center; gap: 7px; padding: 4px 6px 6px 8px; color: #938c80; font-size: 10.5px; letter-spacing: .1em; text-transform: uppercase; }
      .vhead svg { width: 12px; height: 12px; flex: none; }
      .vhead .vx { margin-left: auto; width: 22px; height: 22px; border: 0; border-radius: 6px; background: transparent; color: #938c80; cursor: pointer; display: grid; place-items: center; font-size: 15px; line-height: 1; padding: 0; }
      .vhead .vx:hover { background: #29251f; color: #f0ede6; }
      .vlist { max-height: 228px; overflow-y: auto; margin: 0 -2px; padding: 0 2px; }
      .vitem {
        width: 100%; display: flex; align-items: center; gap: 10px; padding: 8px 9px; border: 0; border-radius: 8px;
        background: transparent; color: #f0ede6; text-align: left; cursor: pointer; font: inherit;
      }
      .vitem:hover, .vitem:focus-visible { background: #26231e; outline: none; }
      .vava { width: 26px; height: 26px; flex: none; border-radius: 7px; display: grid; place-items: center; background: #221f1b; border: 1px solid #343029; color: #b8b2a6; font-size: 11.5px; font-weight: 600; }
      .vmeta { min-width: 0; flex: 1; }
      .vuser { color: #f0ede6; font-size: 13px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
      .vorg { color: #938c80; font-size: 11px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; margin-top: 1px; }
      .vact { flex: none; font-size: 11px; color: #9d968a; }
      .vitem:hover .vact { color: ${ACCENT}; }
      .vsep { height: 1px; background: #302c26; margin: 5px 4px; }
      .vfoot { display: grid; grid-template-columns: 1fr 1fr; gap: 4px; padding: 2px 2px 0; }
      .vbtn {
        height: 31px; padding: 0 9px; border-radius: 7px; border: 1px solid transparent; background: transparent;
        color: #c0baae; font: inherit; font-size: 12px; cursor: pointer; display: flex; align-items: center; justify-content: center; gap: 6px;
        white-space: nowrap; transition: background-color 140ms, color 140ms, border-color 140ms;
      }
      .vbtn:hover { background: #26231e; color: #f0ede6; border-color: #3b362f; }
      .vbtn.vprimary { background: ${ACCENT}; color: #1f1810; font-weight: 600; border-color: transparent; }
      .vbtn.vprimary:hover { filter: brightness(1.06); color: #1f1810; }
      .vbtn svg { width: 13px; height: 13px; flex: none; }
      .vnote { padding: 7px 8px; color: #938c80; font-size: 11.5px; }
      .vk {
        position: fixed; display: none; width: 24px; height: 24px; padding: 0; border-radius: 6px; border: 1px solid transparent;
        background: transparent; color: #938c80; cursor: pointer; place-items: center; z-index: 2147483643; opacity: .8;
      }
      .vk:hover { background: rgba(147,140,128,.16); color: #f0ede6; border-color: rgba(147,140,128,.28); opacity: 1; }
      .vk svg { width: 14px; height: 14px; }
      .vs {
        position: fixed; right: 18px; bottom: 18px; width: 326px; max-width: calc(100vw - 28px); display: none;
        padding: 13px 14px 12px; background: #1b1916; color: #f0ede6; border: 1px solid #39352e; border-radius: 13px;
        box-shadow: 0 18px 48px rgba(0,0,0,.5); z-index: 2147483646; font-size: 13px; line-height: 1.4;
        animation: av-in 180ms cubic-bezier(.2,.8,.2,1);
      }
      .vs-title { display: flex; align-items: center; gap: 8px; font-size: 13.5px; font-weight: 600; color: #f0ede6; }
      .vs-title svg { width: 15px; height: 15px; color: ${ACCENT}; flex: none; }
      .vs-sub { margin: 7px 0 11px; color: #9d968a; font-size: 12px; word-break: break-word; }
      .vs-sub b { color: #d8d2c7; font-weight: 500; }
      .vs-row { display: flex; gap: 7px; align-items: center; }
      .vs-row .vbtn { flex: 1; height: 32px; }
      .vs-row .vbtn.vghost { flex: 0 0 auto; padding: 0 11px; }
      .vt {
        position: fixed; left: 50%; bottom: 54px; transform: translateX(-50%) translateY(6px); opacity: 0; pointer-events: none;
        background: #1c1a17; color: #f0ede6; border: 1px solid #39352e; border-radius: 9px; padding: 8px 13px;
        font-size: 12.5px; z-index: 2147483647; white-space: nowrap; max-width: 86vw; overflow: hidden; text-overflow: ellipsis;
        transition: opacity 170ms cubic-bezier(.2,.8,.2,1), transform 170ms cubic-bezier(.2,.8,.2,1);
        box-shadow: 0 10px 28px rgba(0,0,0,.4);
      }
      .vt.on { opacity: 1; transform: translateX(-50%) translateY(0); }
    `;
    shadow.appendChild(style);

    var KEY_SVG = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="8" cy="15.5" r="4"/><path d="M11 12.5 19.5 4M16.2 7.3l2.6 2.6M13.6 10l2 2"/></svg>';
    var LOCK_SVG = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="5" y="10.5" width="14" height="10" rx="2.2"/><path d="M8 10.5V7.8a4 4 0 0 1 8 0v2.7"/></svg>';
    var WAND_SVG = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M4 20 15.5 8.5M13.5 5.5l1-2 1 2 2 1-2 1-1 2-1-2-2-1zM18.5 13l.7-1.5.7 1.5 1.5.7-1.5.7-.7 1.5-.7-1.5-1.5-.7z"/></svg>';

    var panel = document.createElement("div");
    panel.className = "vp";
    panel.setAttribute("role", "dialog");
    panel.setAttribute("aria-label", "Пароли ASTRA");
    shadow.appendChild(panel);

    var keyBtn = document.createElement("button");
    keyBtn.className = "vk";
    keyBtn.type = "button";
    keyBtn.title = "Пароли ASTRA";
    keyBtn.setAttribute("aria-label", "Пароли ASTRA");
    keyBtn.innerHTML = KEY_SVG;
    shadow.appendChild(keyBtn);

    var saveBubble = document.createElement("div");
    saveBubble.className = "vs";
    saveBubble.setAttribute("role", "dialog");
    shadow.appendChild(saveBubble);

    var toastEl = document.createElement("div");
    toastEl.className = "vt";
    shadow.appendChild(toastEl);

    var mounted = false;
    function mount() {
      if (mounted && host.isConnected) return;
      var root = document.documentElement || document.body;
      if (!root) return;
      root.appendChild(host);
      mounted = true;
    }

    var toastTimer = 0;
    function toast(text) {
      mount();
      toastEl.textContent = String(text || "");
      toastEl.classList.add("on");
      clearTimeout(toastTimer);
      toastTimer = setTimeout(function () { toastEl.classList.remove("on"); }, 2600);
    }

    // ── состояние ──
    var pending = Object.create(null);
    var reqSeq = 0;
    var activeInput = null;
    var activeKind = "";
    var entries = [];
    var config = { autofill: true, available: true };
    var panelOpen = false;
    var suppressFocusUntil = 0;

    function isVisible(el) {
      if (!el || !el.isConnected) return false;
      var r = el.getBoundingClientRect();
      if (r.width < 2 || r.height < 2) return false;
      var cs = getComputedStyle(el);
      return cs.visibility !== "hidden" && cs.display !== "none" && cs.opacity !== "0";
    }

    function inputType(el) { return (el && el.tagName === "INPUT" ? (el.getAttribute("type") || "text") : "").toLowerCase(); }

    function isUsernameLike(el) {
      if (!el || el.tagName !== "INPUT") return false;
      var t = inputType(el);
      if (t !== "text" && t !== "email" && t !== "tel" && t !== "") return false;
      if (el.disabled || el.readOnly) return false;
      var ac = (el.getAttribute("autocomplete") || "").toLowerCase();
      if (ac.indexOf("username") >= 0 || ac === "email") return true;
      var scope = el.form || el.closest("form");
      if (scope && scope.querySelector('input[type="password"]')) return true;
      var p = el.parentElement;
      for (var i = 0; i < 3 && p; i++) {
        try { if (p.querySelector && p.querySelector('input[type="password"]')) return true; } catch (_) {}
        p = p.parentElement;
      }
      return false;
    }

    function scopeOf(el) {
      try { return (el && (el.form || el.closest("form"))) || (el && el.parentElement) || document; } catch (_) { return document; }
    }

    function visiblePasswordFields(scope) {
      var out = [];
      try {
        var list = (scope || document).querySelectorAll('input[type="password"]');
        for (var i = 0; i < list.length; i++) {
          var el = list[i];
          if (el.disabled || el.readOnly) continue;
          if (isVisible(el)) out.push(el);
        }
      } catch (_) {}
      return out;
    }

    function findPasswordFor(el) {
      var passes = visiblePasswordFields(scopeOf(el));
      if (!passes.length) passes = visiblePasswordFields(document);
      if (!passes.length) return null;
      if (activeKind === "password" && activeInput && inputType(activeInput) === "password" && isVisible(activeInput)) return activeInput;
      if (el) {
        var all = [];
        try { all = Array.prototype.slice.call((scopeOf(el) || document).querySelectorAll("input")); } catch (_) {}
        var idx = all.indexOf(el);
        if (idx >= 0) {
          for (var i = idx + 1; i < all.length; i++) if (inputType(all[i]) === "password" && passes.indexOf(all[i]) >= 0) return all[i];
        }
      }
      return passes[0];
    }

    function findUsernameFor(pass) {
      var scope = scopeOf(pass);
      var all = [];
      try { all = Array.prototype.slice.call(scope.querySelectorAll("input")); } catch (_) {}
      var idx = pass ? all.indexOf(pass) : -1;
      var best = null;
      for (var i = 0; i < all.length; i++) {
        var el = all[i];
        if (el === pass || !isUsernameLike(el) || el.disabled || el.readOnly || !isVisible(el)) continue;
        var ac = (el.getAttribute("autocomplete") || "").toLowerCase();
        if (ac.indexOf("username") >= 0 || ac === "email") return el;
        if (idx < 0 || i < idx) best = el;
      }
      return best;
    }

    function setNativeValue(input, value) {
      try {
        var desc = Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, "value");
        if (desc && desc.set) desc.set.call(input, value); else input.value = value;
      } catch (_) { try { input.value = value; } catch (_) {} }
      try { input.dispatchEvent(new Event("input", { bubbles: true })); } catch (_) {}
      try { input.dispatchEvent(new Event("change", { bubbles: true })); } catch (_) {}
    }

    function closeAll() {
      panelOpen = false;
      panel.style.display = "none";
      keyBtn.style.display = "none";
      activeInput = null;
      activeKind = "";
      entries = [];
    }

    function closePanelOnly() {
      panelOpen = false;
      panel.style.display = "none";
    }

    function positionNear(el, box, gap) {
      var r = el.getBoundingClientRect();
      var w = box.offsetWidth || 316;
      var h = box.offsetHeight || 120;
      var vw = window.innerWidth, vh = window.innerHeight;
      var left = Math.min(Math.max(8, r.left), Math.max(8, vw - w - 8));
      var top = r.bottom + gap;
      if (top + h > vh - 8) {
        var above = r.top - h - gap;
        top = above >= 8 ? above : Math.max(8, vh - h - 8);
      }
      box.style.left = Math.round(left) + "px";
      box.style.top = Math.round(top) + "px";
    }

    function positionKeyBtn(el) {
      var r = el.getBoundingClientRect();
      keyBtn.style.left = Math.round(r.right - 27) + "px";
      keyBtn.style.top = Math.round(r.top + Math.max(2, (r.height - 24) / 2)) + "px";
      keyBtn.style.display = "grid";
    }

    function el(tag, cls, text) {
      var e = document.createElement(tag);
      if (cls) e.className = cls;
      if (text !== undefined && text !== null) e.textContent = String(text);
      return e;
    }

    function hostOf(origin) {
      try { return new URL(origin).host; } catch (_) { return String(origin || ""); }
    }

    function initials(user, origin) {
      var s = (user || "").trim();
      if (s) return s.slice(0, 1).toUpperCase();
      var h = hostOf(origin).replace(/^www\./i, "");
      return (h.slice(0, 1) || "?").toUpperCase();
    }

    function renderPanel(showGen, showManage) {
      panel.textContent = "";
      var head = el("div", "vhead");
      var ico = el("span"); ico.innerHTML = KEY_SVG; head.appendChild(ico.firstChild);
      head.appendChild(el("span", "", "ASTRA · Пароли"));
      var x = el("button", "vx", "×"); x.type = "button"; x.setAttribute("aria-label", "Закрыть");
      x.addEventListener("click", function (e) { e.stopPropagation(); closeAll(); });
      head.appendChild(x);
      panel.appendChild(head);

      if (entries.length > 0) {
        var list = el("div", "vlist");
        entries.forEach(function (entry) {
          var b = el("button", "vitem"); b.type = "button";
          b.appendChild(el("span", "vava", initials(entry.username, entry.origin)));
          var meta = el("span", "vmeta");
          meta.appendChild(el("div", "vuser", entry.username || "Без имени пользователя"));
          meta.appendChild(el("div", "vorg", hostOf(entry.origin)));
          b.appendChild(meta);
          b.appendChild(el("span", "vact", "Заполнить"));
          b.addEventListener("click", function () { fillCredential(entry); });
          list.appendChild(b);
        });
        panel.appendChild(list);
      } else {
        panel.appendChild(el("div", "vnote", config.available ? "Для этого сайта сохранённых паролей пока нет." : "Хранилище паролей недоступно."));
      }

      panel.appendChild(el("div", "vsep"));
      var foot = el("div", "vfoot");
      if (showGen) {
        var gen = el("button", "vbtn"); gen.type = "button";
        var gi = el("span"); gi.innerHTML = WAND_SVG; gen.appendChild(gi.firstChild);
        gen.appendChild(el("span", "", "Сгенерировать"));
        gen.addEventListener("click", function () { generateAndFill(); });
        foot.appendChild(gen);
      }
      if (showManage) {
        var man = el("button", "vbtn"); man.type = "button";
        var mi = el("span"); mi.innerHTML = KEY_SVG; man.appendChild(mi.firstChild);
        man.appendChild(el("span", "", "Хранилище"));
        man.addEventListener("click", function () { post({ type: "vaultOpen" }); closeAll(); });
        foot.appendChild(man);
      }
      if (foot.childNodes.length > 0) panel.appendChild(foot);
    }

    function openPanel(auto) {
      if (!activeInput || !activeInput.isConnected) return;
      mount();
      var showGen = visiblePasswordFields(scopeOf(activeInput)).length > 0 || visiblePasswordFields(document).length > 0;
      renderPanel(showGen, true);
      keyBtn.style.display = "none";
      panel.style.display = "block";
      panelOpen = true;
      positionNear(activeInput, panel, 6);
    }

    function handleDeliver(reqId, data) {
      var ctx = pending[reqId];
      if (!ctx) return;
      delete pending[reqId];
      if (data && data.autofill === false) { config.autofill = false; return; }
      config.autofill = true;
      config.available = !(data && data.available === false);
      entries = (data && Array.isArray(data.entries)) ? data.entries : [];
      if (!activeInput || activeInput !== ctx.input || !activeInput.isConnected) return;
      if (!config.available) return;
      if (entries.length > 0) {
        openPanel(true);
      } else if (activeKind === "password") {
        // небольшая иконка ключа для доступа к генератору и хранилищу
        mount();
        positionKeyBtn(activeInput);
      }
    }

    function queryFor(input, kind) {
      mount();
      closePanelOnly();
      keyBtn.style.display = "none";
      activeInput = input;
      activeKind = kind;
      entries = [];
      var id = ++reqSeq;
      pending[id] = { input: input };
      post({ type: "vaultQuery", reqId: id });
      setTimeout(function () { if (pending[id]) delete pending[id]; }, 5000);
    }

    function fillCredential(entry) {
      if (!entry) return;
      var pass = activeKind === "password" && activeInput && inputType(activeInput) === "password" ? activeInput : findPasswordFor(activeInput);
      var user = activeKind === "username" && activeInput && isUsernameLike(activeInput) ? activeInput : findUsernameFor(pass);
      if (!pass && !user) return;
      if (user && entry.username) setNativeValue(user, entry.username);
      if (pass) setNativeValue(pass, entry.password);
      post({ type: "vaultUsed", id: entry.id || "" });
      // программный фокус после подстановки не должен снова открывать панель
      suppressFocusUntil = Date.now() + 600;
      try { if (pass) pass.focus({ preventScroll: true }); else if (user) user.focus({ preventScroll: true }); } catch (_) {}
      closeAll();
    }

    function randomPassword(len) {
      var lower = "abcdefghijkmnopqrstuvwxyz", upper = "ABCDEFGHJKLMNPQRSTUVWXYZ", digits = "23456789", sym = "!@#$%^&*-_=+?";
      var pools = [lower, upper, digits, sym], all = lower + upper + digits + sym;
      var out = [], arr = new Uint32Array(len + 8);
      (window.crypto || window.msCrypto).getRandomValues(arr);
      for (var i = 0; i < pools.length; i++) out.push(pools[i].charAt(arr[i] % pools[i].length));
      var j = 0;
      while (out.length < len) { out.push(all.charAt(arr[(j++ + pools.length) % arr.length] % all.length)); }
      for (var k = out.length - 1; k > 0; k--) {
        var r = arr[(k + 3) % arr.length], m = k + 1;
        var t = out[k]; out[k] = out[r % m]; out[r % m] = t;
      }
      return out.join("");
    }

    function generateAndFill() {
      var pass = activeKind === "password" && activeInput && inputType(activeInput) === "password" ? activeInput : findPasswordFor(activeInput);
      if (!pass) { toast("На странице не найдено поле пароля"); return; }
      var pwd = randomPassword(20);
      var scope = scopeOf(pass);
      var fields = visiblePasswordFields(scope);
      if (fields.indexOf(pass) < 0) fields = [pass];
      fields.forEach(function (f) { setNativeValue(f, pwd); });
      // на формах регистрации часто есть подтверждение пароля — заполняем и его
      var confirm = scope.querySelectorAll('input[type="password"]');
      for (var i = 0; i < confirm.length; i++) { if (isVisible(confirm[i])) setNativeValue(confirm[i], pwd); }
      suppressFocusUntil = Date.now() + 600;
      try { pass.focus({ preventScroll: true }); } catch (_) {}
      closeAll();
      toast("Надёжный пароль сгенерирован и вписан в форму");
      offerAfterSave = { username: (function () { var u = findUsernameFor(pass); return u ? u.value.trim() : ""; })(), password: pwd, at: Date.now() };
    }

    // ── предложение сохранить пароль ──
    var lastOfferKey = "", lastOfferAt = 0, offerAfterSave = null;

    function collectCredentials() {
      var passes = [];
      try { passes = Array.prototype.slice.call(document.querySelectorAll('input[type="password"]')); } catch (_) {}
      var pass = null, pwd = "";
      for (var i = passes.length - 1; i >= 0; i--) {
        var elp = passes[i];
        if (elp.disabled || !isVisible(elp)) continue;
        if (elp.value && elp.value.length > 0) { pass = elp; pwd = elp.value; break; }
      }
      if (!pwd && offerAfterSave && Date.now() - offerAfterSave.at < 120000) pwd = offerAfterSave.password;
      if (!pwd) return;
      var user = pass ? findUsernameFor(pass) : null;
      var uname = user ? String(user.value || "").trim() : "";
      if (!uname && offerAfterSave) uname = offerAfterSave.username || "";
      var key = uname + "\u0001" + pwd;
      var now = Date.now();
      if (key === lastOfferKey && now - lastOfferAt < 60000) return;
      lastOfferKey = key; lastOfferAt = now;
      post({ type: "vaultOffer", username: uname, password: pwd });
    }

    function isLoginClick(target) {
      if (!target || !target.closest) return false;
      var btn = target.closest('button, input[type="submit"], input[type="button"], [role="button"]');
      if (!btn) return false;
      var t = (btn.tagName === "INPUT" ? (btn.value || "") : (btn.innerText || btn.textContent || "")).trim().toLowerCase();
      if (btn.type === "submit") return true;
      if (btn.type === "button" || btn.tagName === "BUTTON" || btn.getAttribute("role") === "button") {
        if (/(войти|вход|авториз|логин|login|log in|sign in|signin|продолжить|continue|далее|next|отправить|submit)/i.test(t)) return true;
      }
      return false;
    }

    document.addEventListener("submit", function () { try { collectCredentials(); } catch (_) {} }, true);
    document.addEventListener("click", function (e) {
      try {
        if (!isLoginClick(e.target)) return;
        var btn = e.target.closest("form, [class]");
        var scope = e.target.form || e.target.closest("form") || (e.target.parentElement && e.target.parentElement.parentElement) || document;
        if (scope && scope.querySelector && !scope.querySelector('input[type="password"]')) return;
        collectCredentials();
      } catch (_) {}
    }, true);

    function showSavePrompt(data) {
      if (!data || !data.password) return;
      mount();
      saveBubble.textContent = "";
      var title = el("div", "vs-title");
      var ico = el("span"); ico.innerHTML = LOCK_SVG; title.appendChild(ico.firstChild);
      title.appendChild(el("span", "", "Сохранить пароль в ASTRA?"));
      saveBubble.appendChild(title);
      var sub = el("div", "vs-sub");
      sub.appendChild(document.createTextNode(hostOf(data.origin || location.origin) + " · "));
      var b = el("b", "", data.username || "без имени пользователя");
      sub.appendChild(b);
      saveBubble.appendChild(sub);
      var row = el("div", "vs-row");
      var save = el("button", "vbtn vprimary", "Сохранить"); save.type = "button";
      var never = el("button", "vbtn vghost", "Не сейчас"); never.type = "button";
      save.addEventListener("click", function () {
        post({ type: "vaultSaveConfirm", username: data.username || "", password: data.password });
        saveBubble.style.display = "none";
        toast("Пароль сохранён в хранилище ASTRA");
      });
      never.addEventListener("click", function () { post({ type: "vaultDismiss" }); saveBubble.style.display = "none"; });
      row.appendChild(save); row.appendChild(never);
      saveBubble.appendChild(row);
      saveBubble.style.display = "block";
    }

    // ── события страницы ──
    document.addEventListener("focusin", function (e) {
      if (Date.now() < suppressFocusUntil) return;
      var target = e.target;
      if (!target || target.tagName !== "INPUT") return;
      var t = inputType(target);
      if (t === "password") {
        if (target.disabled || target.readOnly) return;
        setTimeout(function () { if (document.activeElement === target) queryFor(target, "password"); }, 30);
      } else if (isUsernameLike(target)) {
        setTimeout(function () { if (document.activeElement === target) queryFor(target, "username"); }, 30);
      }
    }, true);

    document.addEventListener("focusout", function (e) {
      if (e.target !== activeInput) return;
      setTimeout(function () {
        if (document.activeElement === activeInput) return;
        if (panelOpen || keyBtn.style.display !== "none") closeAll();
      }, 140);
    }, true);

    document.addEventListener("pointerdown", function (e) {
      try {
        if (!e.composedPath || e.composedPath().indexOf(host) < 0) {
          if (panelOpen || keyBtn.style.display !== "none") {
            panelOpen = false; panel.style.display = "none"; keyBtn.style.display = "none";
          }
        }
      } catch (_) {}
    }, true);

    document.addEventListener("keydown", function (e) {
      if (e.key === "Escape" && panelOpen) {
        closePanelOnly();
        e.stopPropagation();
      }
    }, true);

    function reposition() {
      if (panelOpen && activeInput && activeInput.isConnected) positionNear(activeInput, panel, 6);
      else if (keyBtn.style.display !== "none" && activeInput && activeInput.isConnected) positionKeyBtn(activeInput);
    }
    window.addEventListener("scroll", reposition, true);
    window.addEventListener("resize", reposition, true);

    // клики внутри теневого DOM не должны считаться «внешними» и снимать фокус с поля
    ["pointerdown", "mousedown"].forEach(function (ev) {
      [panel, keyBtn, saveBubble].forEach(function (node) {
        node.addEventListener(ev, function (e) { e.stopPropagation(); if (ev === "mousedown") e.preventDefault(); }, true);
      });
    });
    keyBtn.addEventListener("click", function (e) {
      e.stopPropagation();
      if (!activeInput || !activeInput.isConnected) return;
      if (panelOpen) { closePanelOnly(); positionKeyBtn(activeInput); return; }
      mount();
      renderPanel(true, true);
      keyBtn.style.display = "none";
      panel.style.display = "block";
      panelOpen = true;
      positionNear(activeInput, panel, 6);
    });

    // ── API для хоста (вызывается через ExecuteScriptAsync) ──
    try {
      Object.defineProperty(window, "__astraVaultDeliver", {
        value: function (reqId, data) { try { handleDeliver(reqId, data); } catch (_) {} },
        writable: false, configurable: false, enumerable: false
      });
      Object.defineProperty(window, "__astraVaultPrompt", {
        value: function (data) { try { showSavePrompt(data); } catch (_) {} },
        writable: false, configurable: false, enumerable: false
      });
      Object.defineProperty(window, "__astraVaultToast", {
        value: function (msg) { try { toast(msg); } catch (_) {} },
        writable: false, configurable: false, enumerable: false
      });
    } catch (_) {}
  } catch (_) {}
})(__ASTRA_VAULT_SECRET__);
""";

    /// <summary>Собирает внедряемый скрипт с уникальным секретом вкладки (защита от подделки сообщений страницей).</summary>
    public static string BuildScript(string secretJson) => Template.Replace("__ASTRA_VAULT_SECRET__", secretJson);
}
