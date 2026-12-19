/* ASTRA hub — расширения (пользовательские скрипты). */
(function () {
  "use strict";
  var H = window.__AstraHub;
  if (!H) return;
  var el = H.el, $ = H.$, hasOwn = H.hasOwn, act = H.act;

  H.S.installed = [];
  H.S.catalog = { loaded: false, items: [], total: 0, q: "", page: 0, pageSize: 24 };
  H.S.busy = "";

  var expanded = {};
  var catTimer = 0;

  var GRANT_INFO = {
    gm_getvalue: "GM_getValue — читать сохранённые значения скрипта",
    gm_setvalue: "GM_setValue — сохранять значения",
    gm_deletevalue: "GM_deleteValue — удалять сохранённые значения",
    gm_listvalues: "GM_listValues — получать список ключей хранилища",
    gm_addvaluechangeListener: "GM_addValueChangeListener — следить за изменениями значений",
    gm_removevaluechangeListener: "GM_removeValueChangeListener — отписываться от изменений",
    gm_addstyle: "GM_addStyle — добавлять стили на страницы",
    gm_addelement: "GM_addElement — добавлять элементы на страницы",
    gm_xmlhttprequest: "GM_xmlhttpRequest — сетевые запросы к разрешённым доменам",
    gm_download: "GM_download — скачивать файлы",
    gm_opentab: "GM_openInTab — открывать новые вкладки",
    gm_setclipboard: "GM_setClipboard — копировать текст в буфер обмена",
    gm_notification: "GM_notification — показывать уведомления",
    gm_registermenucommand: "GM_registerMenuCommand — добавлять команды в меню ASTRA",
    gm_unregistermenucommand: "GM_unregisterMenuCommand — убирать команды из меню",
    gm_getresourcetext: "GM_getResourceText — читать ресурсы @resource",
    gm_getresourceurl: "GM_getResourceURL — получать ссылки на ресурсы @resource",
    gm_log: "GM_log — писать сообщения в консоль"
  };

  function normGrant(g) {
    return String(g || "").toLowerCase().replace(/^gm\./, "gm_");
  }
  function sourceLabel(s) {
    if (s.source === "catalog") return "каталог";
    if (s.source === "url") return "ссылка";
    if (s.source === "file") return "файл";
    if (s.source === "paste") return "код";
    if (s.source === "update") return "обновление";
    return "";
  }
  function updateSourceOf(s) { return s.sourceUrl || s.updateUrl || s.downloadUrl || ""; }
  function setMsg(text, isErr) {
    var m = $("extUrlMsg");
    if (!m) return;
    m.textContent = text || "";
    m.className = "inline-msg" + (isErr ? " err" : "");
  }
  function chips(items, mono) {
    var box = el("div", "chips");
    items.forEach(function (t) { box.appendChild(el("span", "chip" + (mono ? " mono" : ""), t)); });
    return box;
  }

  // ── payload ───────────────────────────────────────────────
  function onPayload(p) {
    if (Array.isArray(p.installed)) H.S.installed = p.installed;
    if (p.catalog && typeof p.catalog === "object") {
      H.S.catalog = {
        loaded: true,
        items: Array.isArray(p.catalog.items) ? p.catalog.items : [],
        total: Number(p.catalog.total) || 0,
        q: String(p.catalog.q || ""),
        page: Number(p.catalog.page) || 0,
        pageSize: Number(p.catalog.pageSize) || 24
      };
    }
    if (hasOwn(p, "busy")) H.S.busy = p.busy ? String(p.busy) : "";
    if (hasOwn(p, "preview")) {
      var pv = p.preview || null;
      H.S.preview = pv;
      if (pv) {
        var cur = H.S.modal;
        var pvSig = "pv:" + (pv.sig || pv.token);
        if (!cur || cur.type !== "preview" || cur.sig !== pvSig) {
          H.openModal({ type: "preview", token: pv.token, sig: pvSig });
        }
      } else if (H.S.modal && H.S.modal.type === "preview") {
        H.closeModal({ silent: true });
      }
    }
    render();
  }

  // ── installed list ────────────────────────────────────────
  function renderBusy() {
    var b = $("extBusy");
    if (!b) return;
    b.textContent = "";
    if (H.S.busy) {
      b.style.display = "flex";
      b.appendChild(el("span", "spinner"));
      b.appendChild(el("span", "", H.S.busy));
    } else {
      b.style.display = "none";
    }
  }

  function renderInstalled() {
    var wrap = $("extInstalledWrap");
    if (!wrap) return;
    wrap.textContent = "";
    var list = H.S.installed || [];
    var head = el("div", "section-head");
    head.appendChild(el("h2", "", "Установленные"));
    if (list.length) head.appendChild(el("span", "sc", H.pluralCount(list.length, "расширение", "расширения", "расширений")));
    head.appendChild(el("span", "spacer"));
    var updatable = list.filter(function (s) { return s.enabled && updateSourceOf(s); });
    if (updatable.length) {
      var updAll = el("button", "btn btn-sm", "Проверить обновления");
      updAll.type = "button"; updAll.title = "Обновить все расширения из их источников";
      updAll.addEventListener("click", function () { act("extUpdateAll"); });
      head.appendChild(updAll);
    }
    wrap.appendChild(head);

    if (!list.length) {
      var em = el("div", "empty");
      em.appendChild(el("b", "", H.S.settings.userscriptsEnabled === false ? "Расширения выключены" : "Расширения ещё не установлены"));
      em.appendChild(document.createTextNode("Установите скрипт по ссылке, из файла, вставьте код или выберите подходящий в каталоге Greasy Fork ниже."));
      wrap.appendChild(em);
      return;
    }
    list.forEach(function (s) { wrap.appendChild(buildCard(s)); });
  }

  function buildCard(s) {
    var card = el("div", "card ext-card" + (s.enabled ? "" : " disabled"));
    var top = el("div", "ext-top");
    top.appendChild(el("div", "ext-ico", H.letterOf(s.name)));
    var body = el("div", "ext-body");

    var nameRow = el("div", "ext-name");
    var nameEl = el("span", "", s.name || "Без названия");
    nameEl.title = s.name || "";
    nameRow.appendChild(nameEl);
    if (s.version) nameRow.appendChild(el("span", "ext-ver", "v" + s.version));
    var srcLabel = sourceLabel(s);
    if (srcLabel) nameRow.appendChild(el("span", "badge", srcLabel));
    if (!s.enabled) nameRow.appendChild(el("span", "badge", "выключено"));
    if (s.lastError) nameRow.appendChild(el("span", "badge", "ошибка запуска"));
    body.appendChild(nameRow);

    if (s.description) {
      var desc = el("div", "ext-desc", s.description); desc.title = s.description;
      body.appendChild(desc);
    }

    var meta = el("div", "ext-meta");
    if (s.author) meta.appendChild(el("span", "", "автор: " + s.author));
    var siteCount = (Number(s.matchesCount) || (s.matches || []).length) + ((s.includes || []).length);
    if (siteCount) meta.appendChild(el("span", "", H.pluralCount(siteCount, "правило", "правила", "правил") + " запуска"));
    if ((s.grants || []).length) meta.appendChild(el("span", "", "GM-прав: " + s.grants.length));
    if (s.valuesCount) meta.appendChild(el("span", "", "значений: " + s.valuesCount));
    if (s.requires && s.requires.length) meta.appendChild(el("span", "", "@require: " + s.requires.length));
    if (s.resources) meta.appendChild(el("span", "", "@resource: " + s.resources));
    if (s.updatedAt) meta.appendChild(el("span", "", "обновлён " + H.fmtAgo(s.updatedAt)));
    body.appendChild(meta);
    top.appendChild(body);

    var actions = el("div", "ext-actions");
    var sw = el("button", "switch" + (s.enabled ? " on" : ""));
    sw.type = "button"; sw.setAttribute("role", "switch"); sw.setAttribute("aria-checked", s.enabled ? "true" : "false");
    sw.title = s.enabled ? "Выключить расширение" : "Включить расширение"; sw.setAttribute("aria-label", sw.title);
    sw.addEventListener("click", function () { act("extToggle", { id: s.id, enabled: !s.enabled }); });
    actions.appendChild(sw);
    if (updateSourceOf(s)) {
      actions.appendChild(H.iconBtn("refresh", "Проверить обновление", "", function () { act("extUpdate", { id: s.id }); }));
    }
    actions.appendChild(H.iconBtn("trash", "Удалить расширение", "danger", function () {
      H.confirmModal("Удалить расширение?",
        "Скрипт «" + (s.name || "") + "» и его сохранённые данные будут удалены без возможности восстановления.",
        "Удалить", function () { act("extDelete", { id: s.id }); });
    }));
    top.appendChild(actions);
    card.appendChild(top);

    if (s.lastError) {
      var err = el("div", "ext-error");
      var when = s.lastErrorAt ? " · " + H.fmtDateTime(s.lastErrorAt) : "";
      err.textContent = "Ошибка выполнения" + when + "\n" + s.lastError;
      card.appendChild(err);
    }

    var foot = el("div", "ext-foot");
    var toggleDetails = el("button", "text-action", expanded[s.id] ? "Свернуть" : "Подробнее");
    toggleDetails.type = "button";
    toggleDetails.addEventListener("click", function () {
      expanded[s.id] = !expanded[s.id];
      renderInstalled();
    });
    foot.appendChild(toggleDetails);
    if (s.lastError) {
      var clearErr = el("button", "text-action", "Сбросить ошибку");
      clearErr.type = "button";
      clearErr.addEventListener("click", function () { act("extClearError", { id: s.id }); });
      foot.appendChild(clearErr);
    }
    card.appendChild(foot);

    if (expanded[s.id]) card.appendChild(buildDetails(s));
    return card;
  }

  function detailRow(key, value) {
    var r = el("div", "dr");
    r.appendChild(el("div", "dk", key));
    var v = el("div", "dv");
    if (typeof value === "string") v.textContent = value; else if (value) v.appendChild(value);
    r.appendChild(v);
    return r;
  }

  function buildDetails(s) {
    var box = el("div", "ext-details");
    var run = (s.runAt || "document-idle") + (s.noframes ? " · только верхний фрейм" : "");
    box.appendChild(detailRow("Запуск", run));

    var patterns = [].concat(s.matches || [], s.includes || []);
    if (patterns.length) {
      box.appendChild(detailRow("Запускается на", chips(patterns.slice(0, 60), true)));
      if (patterns.length > 60) box.appendChild(detailRow("", "… ещё " + (patterns.length - 60)));
    } else box.appendChild(detailRow("Запускается на", "не задано"));
    var excl = [].concat(s.excludes || [], s.excludeMatches || []);
    if (excl.length) box.appendChild(detailRow("Исключения", chips(excl.slice(0, 30), true)));

    var grants = s.grants || [];
    if (grants.length) {
      var gList = el("div", "chips");
      grants.forEach(function (g) {
        var key = normGrant(g);
        gList.appendChild(el("span", "chip" + (GRANT_INFO[key] ? "" : " mono"), GRANT_INFO[key] || g));
      });
      box.appendChild(detailRow("Права GM", gList));
    } else box.appendChild(detailRow("Права GM", "нет — обычный код страницы"));

    var connects = s.connects || [];
    box.appendChild(detailRow("Сеть (@connect)", connects.length ? chips(connects, true) : "только сайты запуска"));

    var reqs = s.requires || [];
    if (reqs.length) {
      var rList = el("div");
      reqs.forEach(function (r) {
        var line = el("div", "mono");
        line.style.marginBottom = "3px";
        line.textContent = (r.ok ? "" : "⚠ ") + (r.url || "");
        line.title = r.url || "";
        if (!r.ok) line.style.color = "#e9a798";
        rList.appendChild(line);
      });
      box.appendChild(detailRow("Зависимости @require", rList));
    }
    if (s.resources) box.appendChild(detailRow("@resource", H.pluralCount(s.resources, "ресурс", "ресурса", "ресурсов")));

    box.appendChild(detailRow("Хранилище", H.pluralCount(s.valuesCount || 0, "значение", "значения", "значений") + " · код " + H.fmtBytes(s.codeBytes || 0)));
    var dates = [];
    if (s.installedAt) dates.push("установлен " + H.fmtDateTime(s.installedAt));
    if (s.updatedAt && s.updatedAt !== s.installedAt) dates.push("обновлён " + H.fmtDateTime(s.updatedAt));
    if (dates.length) box.appendChild(detailRow("Даты", dates.join(" · ")));

    var srcUrl = updateSourceOf(s);
    if (/^https?:\/\//i.test(srcUrl)) {
      var openBtn = el("button", "text-action", "Открыть источник");
      openBtn.type = "button";
      openBtn.addEventListener("click", function () { act("openUrl", { url: srcUrl }); });
      box.appendChild(detailRow("Источник", openBtn));
    }
    return box;
  }

  // ── catalog ───────────────────────────────────────────────
  function requestCatalog(q, page) {
    q = String(q || "").trim();
    page = Math.max(0, Number(page) || 0);
    if (!H.HAS_HOST) return;
    act("extCatalog", { q: q, page: page });
  }

  function renderCatalog() {
    var list = $("catList"), pager = $("catPager"), countEl = $("catCount");
    if (!list || !pager) return;
    list.textContent = ""; pager.textContent = "";
    var cat = H.S.catalog;
    if (!cat.loaded) {
      countEl.textContent = "";
      list.appendChild(el("div", "empty", H.HAS_HOST ? "Загрузка каталога…" : "Каталог доступен внутри ASTRA."));
      return;
    }
    var total = cat.total || 0, pageSize = cat.pageSize || 24;
    var pages = Math.max(1, Math.ceil(total / pageSize));
    var page = Math.min(Math.max(0, cat.page || 0), pages - 1);
    countEl.textContent = cat.q ? "найдено: " + H.fmtNum(total) : "всего: " + H.fmtNum(total);
    if (!cat.items.length) {
      var em = el("div", "empty");
      em.appendChild(el("b", "", cat.q ? "Ничего не найдено" : "Каталог пуст"));
      em.appendChild(document.createTextNode(cat.q ? "Попробуйте изменить запрос или искать по автору." : "Не удалось загрузить каталог Greasy Fork."));
      list.appendChild(em);
      return;
    }
    var byCatalogId = {}, byUrl = {};
    (H.S.installed || []).forEach(function (s) {
      if (s.catalogId) byCatalogId[String(s.catalogId)] = s;
      if (s.sourceUrl) byUrl[String(s.sourceUrl).toLowerCase()] = s;
    });
    var wrap = el("div", "cat-list");
    cat.items.forEach(function (c) {
      var row = el("div", "cat-item");
      row.appendChild(el("div", "glyph sm", H.letterOf(c.name)));
      var main = el("div", "cat-main");
      var t = el("div", "cat-title");
      var nm = el("span", "cat-name", c.name || "Без названия"); nm.title = c.name || "";
      t.appendChild(nm);
      if (c.version) t.appendChild(el("span", "ext-ver", "v" + c.version));
      main.appendChild(t);
      if (c.description) {
        var d = el("div", "cat-desc", c.description); d.title = c.description;
        main.appendChild(d);
      }
      var meta = el("div", "cat-meta");
      var parts = [];
      if (c.rating) parts.push("★ " + Number(c.rating).toFixed(1));
      if (c.total) parts.push(H.fmtNum(c.total) + " устан.");
      if (c.daily) parts.push(H.fmtNum(c.daily) + "/день");
      if (c.author) parts.push(c.author);
      parts.forEach(function (x) { meta.appendChild(el("span", "", x)); });
      (c.tags || []).slice(0, 3).forEach(function (tg) { meta.appendChild(el("span", "tag", "#" + tg)); });
      main.appendChild(meta);
      row.appendChild(main);

      var ex = byCatalogId[String(c.id)] || byUrl[String(c.codeUrl || "").toLowerCase()];
      if (ex) {
        var mark = el("span", "badge acc", "Установлено");
        mark.title = (ex.name || "") + (ex.version ? " · v" + ex.version : "");
        row.appendChild(mark);
      } else {
        var btn = el("button", "btn btn-sm btn-accent", "Установить");
        btn.type = "button";
        btn.addEventListener("click", function () {
          btn.disabled = true; btn.textContent = "Загрузка…";
          act("extCatalogInstall", { id: String(c.id) });
        });
        row.appendChild(btn);
      }
      wrap.appendChild(row);
    });
    list.appendChild(wrap);

    if (pages > 1) {
      var prev = el("button", "btn btn-sm", "← Назад"); prev.type = "button"; prev.disabled = page <= 0;
      prev.addEventListener("click", function () { requestCatalog(cat.q, page - 1); });
      var next = el("button", "btn btn-sm", "Вперёд →"); next.type = "button"; next.disabled = page >= pages - 1;
      next.addEventListener("click", function () { requestCatalog(cat.q, page + 1); });
      pager.appendChild(prev);
      pager.appendChild(el("span", "", "стр. " + (page + 1) + " из " + pages));
      pager.appendChild(next);
    }
  }

  function render() {
    renderBusy();
    renderInstalled();
    renderCatalog();
  }

  // ── install flows ─────────────────────────────────────────
  function submitUrl() {
    var inp = $("extUrl");
    var raw = (inp && inp.value || "").trim();
    if (!raw) { setMsg("Укажите ссылку на скрипт .user.js или страницу Greasy Fork", true); if (inp) inp.focus(); return; }
    if (!/^https?:\/\//i.test(raw)) { setMsg("Ссылка должна начинаться с https://", true); if (inp) inp.focus(); return; }
    setMsg("");
    act("extInstallUrl", { url: raw });
  }

  function submitPaste() {
    var ta = $("pasteCode"), err = $("pasteErr");
    if (!ta) return;
    var code = ta.value || "";
    if (!code.trim()) {
      if (err) err.textContent = "Вставьте код скрипта";
      ta.classList.add("err"); ta.focus();
      return;
    }
    if (code.length > 2 * 1024 * 1024) {
      if (err) err.textContent = "Скрипт больше 2 МБ";
      return;
    }
    H.closeModal({ silent: true });
    act("extInstallCode", { code: code, name: "script.user.js", source: "paste" });
  }

  function onFilePicked(ev) {
    var input = ev.target;
    var f = input.files && input.files[0];
    try { input.value = ""; } catch (e) {}
    if (!f) return;
    if (f.size > 2 * 1024 * 1024) { setMsg("Файл больше 2 МБ", true); return; }
    setMsg("");
    var r = new FileReader();
    r.onload = function () {
      act("extInstallCode", { code: String(r.result || ""), name: f.name || "script.user.js", source: "file" });
    };
    r.onerror = function () { setMsg("Не удалось прочитать файл", true); };
    r.readAsText(f, "utf-8");
  }

  // ── modal builders ────────────────────────────────────────
  function addCloseButton(card) {
    var x = el("button", "x-close"); x.type = "button"; x.title = "Закрыть (Esc)"; x.setAttribute("aria-label", "Закрыть");
    x.appendChild(H.icon("x"));
    x.addEventListener("click", function () { H.closeModal(); });
    card.appendChild(x);
  }

  H.modalBuilders.paste = function (card) {
    addCloseButton(card);
    card.appendChild(el("h2", "", "Установка из кода"));
    var sub = el("div", "m-sub", "Вставьте код пользовательского скрипта вместе с блоком ==UserScript== … ==/UserScript==.");
    card.appendChild(sub);
    var ta = el("textarea", "input mono");
    ta.id = "pasteCode"; ta.rows = 12; ta.spellcheck = false;
    ta.style.minHeight = "230px"; ta.setAttribute("data-autofocus", "");
    ta.placeholder = "// ==UserScript==\n// @name         Мой скрипт\n// @match        https://example.com/*\n// @grant        GM_addStyle\n// ==/UserScript==";
    ta.addEventListener("input", function () {
      ta.classList.remove("err");
      var e = $("pasteErr"); if (e) e.textContent = "";
    });
    card.appendChild(ta);
    var err = el("div", "form-err"); err.id = "pasteErr";
    card.appendChild(err);
    var actions = el("div", "modal-actions");
    var hint = el("span", "hint", "Перед установкой будет показан список разрешений");
    actions.appendChild(hint);
    var cancel = el("button", "btn", "Отмена"); cancel.type = "button";
    cancel.addEventListener("click", function () { H.closeModal({ silent: true }); });
    var ok = el("button", "btn btn-accent", "Проверить"); ok.type = "button"; ok.setAttribute("data-primary", "");
    ok.addEventListener("click", submitPaste);
    actions.appendChild(cancel); actions.appendChild(ok);
    card.appendChild(actions);
  };

  H.modalBuilders.preview = function (card, m) {
    var pv = H.S.preview;
    if (!pv) return;
    addCloseButton(card);
    card.appendChild(el("h2", "", pv.isUpdate ? "Обновление расширения" : "Установка расширения"));
    card.appendChild(el("div", "m-sub", pv.sourceUrl || "Код вставлен вручную"));

    var head = el("div", "pv-head");
    head.appendChild(el("div", "ext-ico", H.letterOf(pv.name)));
    var info = el("div", "pv-body");
    info.style.flex = "1"; info.style.minWidth = "0";
    var nameRow = el("div", "pv-name");
    nameRow.appendChild(el("span", "", pv.name || "Без названия"));
    if (pv.isUpdate && pv.existingVersion && pv.existingVersion !== pv.version) {
      nameRow.appendChild(el("span", "ext-ver", (pv.existingVersion || "?") + " → " + (pv.version || "?")));
    } else if (pv.version) {
      nameRow.appendChild(el("span", "ext-ver", "v" + pv.version));
    }
    if (pv.isUpdate) nameRow.appendChild(el("span", "badge acc", "обновление"));
    info.appendChild(nameRow);
    var author = pv.author ? "автор: " + pv.author : "автор не указан";
    if (pv.namespace) author += " · " + pv.namespace;
    info.appendChild(el("div", "pv-author", author));
    if (pv.description) info.appendChild(el("div", "pv-desc", pv.description));
    var meta = el("div", "pv-meta");
    meta.appendChild(el("span", "", "размер: " + H.fmtBytes(pv.codeBytes || 0)));
    meta.appendChild(el("span", "", "запуск: " + (pv.runAt || "document-idle")));
    if (pv.noFrames) meta.appendChild(el("span", "", "только верхний фрейм"));
    info.appendChild(meta);
    head.appendChild(info);
    card.appendChild(head);

    // Сайты
    var permSites = el("div", "perm");
    var hSites = el("h4"); hSites.appendChild(H.icon("puzzle")); hSites.appendChild(el("span", "", "Запускается на страницах"));
    permSites.appendChild(hSites);
    var allPatterns = [];
    (pv.matches || []).forEach(function (x) { allPatterns.push({ t: "match", v: x }); });
    (pv.includes || []).forEach(function (x) { allPatterns.push({ t: "include", v: x }); });
    if (allPatterns.length) {
      var ul = el("ul");
      allPatterns.slice(0, 24).forEach(function (x) {
        var li = el("li", "mono");
        li.textContent = x.v + (x.t === "include" ? "   (@include)" : "");
        ul.appendChild(li);
      });
      permSites.appendChild(ul);
      if (allPatterns.length > 24) permSites.appendChild(el("div", "pnote", "… и ещё " + H.pluralCount(allPatterns.length - 24, "правило", "правила", "правил")));
      var excl = [].concat(pv.excludes || [], pv.excludeMatches || []);
      if (excl.length) permSites.appendChild(el("div", "pnote", "Не запускается: " + excl.slice(0, 6).join(", ") + (excl.length > 6 ? " …" : "")));
    } else {
      permSites.appendChild(el("div", "pnote", "В заголовке не указаны @match или @include — скрипт не будет запускаться."));
    }
    card.appendChild(permSites);

    // GM-возможности
    var permGm = el("div", "perm");
    var hGm = el("h4"); hGm.appendChild(H.icon("shield")); hGm.appendChild(el("span", "", "Возможности GM"));
    permGm.appendChild(hGm);
    var grants = pv.grants || [];
    if (grants.length) {
      var gul = el("ul");
      grants.forEach(function (g) {
        var key = normGrant(g);
        gul.appendChild(el("li", "", GRANT_INFO[key] || String(g)));
      });
      permGm.appendChild(gul);
      permGm.appendChild(el("div", "pnote", "GM-функции доступны только коду скрипта: страница не может их вызвать или прочитать токен."));
    } else {
      permGm.appendChild(el("div", "pnote", "Скрипт не запрашивает GM-прав и работает как обычный пользовательский код на страницах выше."));
    }
    card.appendChild(permGm);

    // Сеть
    var permNet = el("div", "perm");
    var hNet = el("h4"); hNet.appendChild(H.icon("link")); hNet.appendChild(el("span", "", "Сетевые запросы (@connect)"));
    permNet.appendChild(hNet);
    var connects = pv.connects || [];
    if (connects.length) {
      var chipsBox = el("div", "plist");
      connects.forEach(function (c) { chipsBox.appendChild(el("span", "chip mono", c)); });
      permNet.appendChild(chipsBox);
      permNet.appendChild(el("div", "pnote", "GM_xmlhttpRequest и GM_download работают только с этими доменами и доменом страницы запуска. Запросы к доменам вне списка блокируются."));
    } else {
      permNet.appendChild(el("div", "pnote", "Сетевые запросы скрипта ограничены сайтами, на которых он запускается."));
    }
    card.appendChild(permNet);

    // Зависимости
    var reqs = pv.requires || [];
    if (reqs.length || pv.resourceCount) {
      var permReq = el("div", "perm");
      var hReq = el("h4"); hReq.appendChild(H.icon("file")); hReq.appendChild(el("span", "", "Зависимости и ресурсы"));
      permReq.appendChild(hReq);
      if (reqs.length) {
        var rul = el("ul");
        reqs.slice(0, 8).forEach(function (u) { var li = el("li", "mono"); li.textContent = u; rul.appendChild(li); });
        if (reqs.length > 8) { var more = el("li"); more.textContent = "… и ещё " + (reqs.length - 8); rul.appendChild(more); }
        permReq.appendChild(rul);
      }
      permReq.appendChild(el("div", "pnote",
        (reqs.length ? "Код @require будет загружен с указанных адресов при установке." : "") +
        (pv.resourceCount ? (reqs.length ? " " : "") + H.pluralCount(pv.resourceCount, "ресурс @resource", "ресурса @resource", "ресурсов @resource") + " будут сохранены вместе со скриптом." : "")));
      card.appendChild(permReq);
    }

    var warn = el("div", "pv-warn");
    warn.appendChild(H.icon("warn"));
    warn.appendChild(el("div", "", "Устанавливайте только скрипты из доверенных источников: код выполняется на перечисленных сайтах с указанными возможностями. ASTRA не проверяет содержимое скриптов."));
    card.appendChild(warn);

    if (pv.error) {
      var pvErr = el("div", "form-err", pv.error);
      pvErr.style.marginTop = "10px";
      card.appendChild(pvErr);
    }

    var actions = el("div", "modal-actions");
    actions.appendChild(el("span", "hint", "Ctrl+Enter — подтвердить"));
    var cancel = el("button", "btn", "Отмена"); cancel.type = "button";
    cancel.addEventListener("click", function () { H.closeModal(); });
    var confirm = el("button", "btn btn-accent", pv.isUpdate ? "Обновить" : "Установить"); confirm.type = "button"; confirm.setAttribute("data-primary", "");
    confirm.addEventListener("click", function () {
      confirm.disabled = true; cancel.disabled = true;
      confirm.textContent = pv.isUpdate ? "Обновление…" : "Установка…";
      act("extConfirm", { token: pv.token });
    });
    actions.appendChild(cancel); actions.appendChild(confirm);
    card.appendChild(actions);
  };

  // ── init ──────────────────────────────────────────────────
  function init() {
    H.modalDismiss = function (m) {
      if (m.type === "preview") {
        var token = (H.S.preview && H.S.preview.token) || m.token;
        if (token) act("extCancel", { token: token });
        H.S.preview = null;
      }
    };
    var urlBtn = $("extUrlBtn"); if (urlBtn) urlBtn.addEventListener("click", submitUrl);
    var urlInp = $("extUrl");
    if (urlInp) {
      urlInp.addEventListener("keydown", function (e) { if (e.key === "Enter") { e.preventDefault(); submitUrl(); } });
      urlInp.addEventListener("input", function () { if ((urlInp.value || "").trim()) setMsg(""); });
    }
    var fileBtn = $("extFileBtn"), fileInp = $("extFile");
    if (fileBtn && fileInp) {
      fileBtn.addEventListener("click", function () { fileInp.click(); });
      fileInp.addEventListener("change", onFilePicked);
    }
    var pasteBtn = $("extPasteBtn");
    if (pasteBtn) pasteBtn.addEventListener("click", function () { H.openModal({ type: "paste", sig: "paste:" + Date.now() }); });
    var catQ = $("catQ");
    if (catQ) {
      catQ.addEventListener("input", function () {
        clearTimeout(catTimer);
        var q = catQ.value || "";
        catTimer = setTimeout(function () { requestCatalog(q, 0); }, 280);
      });
    }
    render();
    if (H.HAS_HOST && !H.S.catalog.loaded) requestCatalog("", 0);
  }

  function renderToggles() {
    H.renderToggles($("extToggles"), [
      { key: "userscriptsEnabled", label: "Расширения включены", hint: "Запускать пользовательские скрипты на сайтах (кроме приватных вкладок)" },
      { key: "userscriptCookies", label: "Cookies в межсайтовых запросах GM_xmlhttpRequest", hint: "Иначе cookies передаются только в запросах к сайту, где запущен скрипт" }
    ]);
  }

  H.register("extensions", { init: init, onPayload: onPayload, renderToggles: renderToggles });
})();
