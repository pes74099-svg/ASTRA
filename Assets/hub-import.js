/* ASTRA hub — импорт данных из других браузеров. */
(function () {
  "use strict";
  var H = window.__AstraHub;
  if (!H) return;
  var el = H.el, $ = H.$, hasOwn = H.hasOwn, act = H.act;

  H.S.profiles = [];
  H.S.scanning = false;
  H.S.importBusy = "";
  H.S.results = [];
  var sel = {};

  function usable(p) { return !!(p && (p.historyCount || p.bookmarkCount || p.loginCount || p.cookieCount)); }
  function isSel(p) { return hasOwn(sel, p.id) ? !!sel[p.id] : false; }
  function cats() {
    return {
      history: !!($("impCatHistory") && $("impCatHistory").checked),
      bookmarks: !!($("impCatBookmarks") && $("impCatBookmarks").checked),
      passwords: !!($("impCatPasswords") && $("impCatPasswords").checked),
      cookies: !!($("impCatCookies") && $("impCatCookies").checked)
    };
  }
  function selectedProfiles() {
    return (H.S.profiles || []).filter(function (p) { return usable(p) && isSel(p); });
  }
  function syncSelection() {
    var seen = {};
    (H.S.profiles || []).forEach(function (p) {
      seen[p.id] = true;
      if (!hasOwn(sel, p.id)) sel[p.id] = true;
    });
    Object.keys(sel).forEach(function (k) { if (!seen[k]) delete sel[k]; });
  }

  function hasOwnProp(o, k) { return Object.prototype.hasOwnProperty.call(o, k); }
  function onPayload(p) {
    if (Array.isArray(p.profiles)) {
      var changed = (p.profiles || []).length !== (H.S.profiles || []).length;
      H.S.profiles = p.profiles;
      syncSelection();
      if (changed) { /* no-op: список изменился, перерисуем ниже */ }
    }
    if (typeof p.scanning === "boolean") H.S.scanning = p.scanning;
    if (typeof p.importBusy === "string") H.S.importBusy = p.importBusy;
    if (Array.isArray(p.results)) H.S.results = p.results;
    render();
  }

  function renderBusy() {
    var b = $("impBusy");
    if (!b) return;
    b.textContent = "";
    var text = H.S.importBusy || (H.S.scanning ? "Сканирование профилей браузеров…" : "");
    if (text) {
      b.style.display = "flex";
      b.appendChild(el("span", "spinner"));
      b.appendChild(el("span", "", text));
    } else b.style.display = "none";
  }

  function statBox(iconName, label, count, locked) {
    var s = el("span", "st" + (count ? "" : " zero"));
    s.appendChild(H.icon(iconName));
    s.appendChild(el("span", "", label + ": " + H.fmtNum(count || 0)));
    if (locked > 0) s.appendChild(el("span", "lock", "· защищено " + H.fmtNum(locked)));
    return s;
  }

  function renderProfiles() {
    var wrap = $("impProfiles"), empty = $("impEmpty");
    if (!wrap || !empty) return;
    wrap.textContent = "";
    var list = H.S.profiles || [];
    if (!list.length) {
      wrap.style.display = "none";
      empty.style.display = "block";
      empty.textContent = H.S.scanning
        ? "Сканирование установленных браузеров…"
        : "Браузеры с данными не найдены. Установите Chrome, Edge, Firefox, Brave, Vivaldi или Yandex Browser и нажмите «Обновить список».";
      return;
    }
    wrap.style.display = "";
    empty.style.display = "none";
    list.forEach(function (p) {
      var ok = usable(p);
      var checked = ok && isSel(p);
      var card = el("label", "prof" + (checked ? " sel" : "") + (ok ? "" : " disabled"));
      var cb = el("input"); cb.type = "checkbox"; cb.checked = checked; cb.disabled = !ok;
      cb.setAttribute("aria-label", p.browser + " " + (p.profileName || ""));
      cb.addEventListener("change", function () {
        sel[p.id] = cb.checked;
        card.classList.toggle("sel", cb.checked);
        updateInfo();
      });
      card.appendChild(cb);
      card.appendChild(el("div", "glyph", p.glyph || H.letterOf(p.browser)));
      var body = el("div", "prof-body");
      var nr = el("div", "prof-name");
      nr.appendChild(el("span", "", p.browser || "Браузер"));
      if (p.profileName && p.profileName !== p.browser) nr.appendChild(el("span", "badge", p.profileName));
      body.appendChild(nr);
      body.appendChild(el("div", "prof-sub", (p.kind === "firefox" ? "Firefox" : "Chromium") + " · локальный профиль"));
      var stats = el("div", "prof-stats");
      stats.appendChild(statBox("history", "История", p.historyCount));
      stats.appendChild(statBox("bookmark", "Закладки", p.bookmarkCount));
      stats.appendChild(statBox("key", "Пароли", p.loginCount, p.lockedLoginCount));
      stats.appendChild(statBox("cookie", "Cookies", p.cookieCount, p.lockedCookieCount));
      body.appendChild(stats);
      if (p.note) body.appendChild(el("div", "prof-note", p.note));
      if (!ok) body.appendChild(el("div", "prof-note", "Нет данных для импорта"));
      card.appendChild(body);
      wrap.appendChild(card);
    });
  }

  function updateInfo() {
    var list = selectedProfiles();
    var c = cats();
    var tot = { history: 0, bookmarks: 0, passwords: 0, cookies: 0 };
    list.forEach(function (p) {
      tot.history += p.historyCount || 0;
      tot.bookmarks += p.bookmarkCount || 0;
      tot.passwords += p.loginCount || 0;
      tot.cookies += p.cookieCount || 0;
    });
    var setCnt = function (id, v) { var e = $(id); if (e) e.textContent = v ? H.fmtNum(v) : ""; };
    setCnt("impCntHistory", tot.history);
    setCnt("impCntBookmarks", tot.bookmarks);
    setCnt("impCntPasswords", tot.passwords);
    setCnt("impCntCookies", tot.cookies);
    var info = $("impSelectedInfo");
    if (info) info.textContent = list.length ? "выбрано: " + H.pluralCount(list.length, "профиль", "профиля", "профилей") : "профили не выбраны";
    var runBtn = $("impRunBtn");
    var busy = !!H.S.importBusy;
    if (runBtn) {
      runBtn.disabled = busy || !list.length || !(c.history || c.bookmarks || c.passwords || c.cookies);
      runBtn.textContent = busy ? "Импорт…" : (list.length ? "Импортировать выбранное (" + list.length + ")" : "Импортировать выбранное");
    }
    var scanBtn = $("impScanBtn"); if (scanBtn) scanBtn.disabled = busy || H.S.scanning;
    var allBtn = $("impAllBtn");
    var usableList = (H.S.profiles || []).filter(usable);
    var anyUnselected = usableList.some(function (p) { return !isSel(p); });
    if (allBtn) {
      allBtn.disabled = busy || !usableList.length;
      allBtn.textContent = anyUnselected ? "Выбрать все" : "Снять выбор";
    }
  }

  function renderResults() {
    var wrap = $("impResults");
    if (!wrap) return;
    wrap.textContent = "";
    var results = H.S.results || [];
    if (!results.length) return;
    var head = el("div", "section-head");
    head.appendChild(el("h2", "", "Результат импорта"));
    wrap.appendChild(head);

    results.forEach(function (r) {
      var card = el("div", "card res-card");
      var h = el("div", "res-head");
      h.appendChild(el("b", "", (r.browser || "Браузер") + (r.profileName ? " · " + r.profileName : "")));
      if (r.error) h.appendChild(el("span", "badge", "ошибка")); else h.appendChild(el("span", "badge", "готово"));
      card.appendChild(h);

      if (r.error) {
        var er = el("div", "res-warn"); er.textContent = r.error; card.appendChild(er);
        wrap.appendChild(card);
        return;
      }

      var grid = el("div", "res-grid");
      // Закладки
      grid.appendChild(resBox("Закладки",
        (r.bookmarksAdded ? "+" : "") + H.fmtNum(r.bookmarksAdded || 0),
        (r.bookmarksSkipped ? "пропущено: " + H.fmtNum(r.bookmarksSkipped) : "новых нет")));
      // История
      grid.appendChild(resBox("История",
        (r.historyAdded ? "+" : "") + H.fmtNum(r.historyAdded || 0),
        (r.historySkipped ? "пропущено: " + H.fmtNum(r.historySkipped) : "новых нет")));
      // Пароли
      var pwdSub = [];
      if (r.loginsUpdated) pwdSub.push("обновлено: " + H.fmtNum(r.loginsUpdated));
      if (r.loginsSkipped) pwdSub.push("пропущено: " + H.fmtNum(r.loginsSkipped));
      var pwdBox = resBox("Пароли", "+" + H.fmtNum(r.loginsAdded || 0), pwdSub.join(" · ") || (r.lockedLogins ? "только защищённые" : "новых нет"));
      if (r.lockedLogins) {
        var lk = el("div", "rs"); lk.textContent = "🔒 защищено v20: " + H.fmtNum(r.lockedLogins) + " — не расшифрованы";
        lk.style.color = "var(--muted)";
        pwdBox.appendChild(lk);
      }
      grid.appendChild(pwdBox);
      // Cookies
      var ckBox = resBox("Cookies", "+" + H.fmtNum(r.cookiesAdded || 0), r.cookiesAdded ? "применены к ASTRA" : "новых нет");
      if (r.lockedCookies) {
        var lc = el("div", "rs"); lc.textContent = "🔒 защищено v20: " + H.fmtNum(r.lockedCookies) + " — не переносятся";
        lc.style.color = "var(--muted)";
        ckBox.appendChild(lc);
      }
      grid.appendChild(ckBox);
      card.appendChild(grid);

      var warns = Array.isArray(r.warnings) ? r.warnings : [];
      if (warns.length) {
        var w = el("div", "res-warn");
        w.appendChild(document.createTextNode(warns.length === 1 ? "Предупреждение:" : "Предупреждения:"));
        var ul = el("ul");
        warns.forEach(function (t) { ul.appendChild(el("li", "", t)); });
        w.appendChild(ul);
        card.appendChild(w);
      }
      wrap.appendChild(card);
    });
  }

  function resBox(title, value, sub) {
    var b = el("div", "res-box");
    b.appendChild(el("div", "rk", title));
    var v = el("div", "rv");
    if (String(value).charAt(0) === "+") {
      v.appendChild(el("span", "plus", "+"));
      v.appendChild(document.createTextNode(String(value).slice(1)));
    } else v.textContent = value;
    b.appendChild(v);
    if (sub) b.appendChild(el("div", "rs", sub));
    return b;
  }

  function render() {
    renderBusy();
    renderProfiles();
    renderResults();
    updateInfo();
  }

  function runImport() {
    if (H.S.importBusy) return;
    var list = selectedProfiles();
    var c = cats();
    if (!list.length) { H.showToast("Выберите хотя бы один профиль", "error"); return; }
    if (!(c.history || c.bookmarks || c.passwords || c.cookies)) { H.showToast("Отметьте хотя бы одну категорию данных", "error"); return; }
    act("importRun", {
      profileIds: list.map(function (p) { return p.id; }),
      history: c.history, bookmarks: c.bookmarks, passwords: c.passwords, cookies: c.cookies
    });
    H.showToast("Импорт запущен…");
  }

  function init() {
    var run = $("impRunBtn"); if (run) run.addEventListener("click", runImport);
    var scan = $("impScanBtn"); if (scan) scan.addEventListener("click", function () { act("importScan"); });
    var all = $("impAllBtn"); if (all) all.addEventListener("click", function () {
      var usableList = (H.S.profiles || []).filter(usable);
      var anyUnselected = usableList.some(function (p) { return !isSel(p); });
      usableList.forEach(function (p) { sel[p.id] = anyUnselected; });
      renderProfiles();
      updateInfo();
    });
    ["impCatHistory", "impCatBookmarks", "impCatPasswords", "impCatCookies"].forEach(function (id) {
      var cb = $(id); if (cb) cb.addEventListener("change", updateInfo);
    });
    render();
  }

  H.register("import", { init: init, onPayload: onPayload });
})();
