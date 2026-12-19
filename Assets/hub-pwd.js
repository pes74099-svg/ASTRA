/* ASTRA hub — менеджер паролей. */
(function () {
  "use strict";
  var H = window.__AstraHub;
  if (!H) return;
  var el = H.el, $ = H.$, hasOwn = H.hasOwn, act = H.act;

  H.S.entries = [];
  H.S.available = true;
  H.S.pwdError = "";

  var revealed = {};
  var genOpts = { length: 20, symbols: true };

  function sourceBadge(src) {
    var s = String(src || "");
    if (!s || s === "manual") return "";
    if (s === "autofill") return "сохранён";
    return s;
  }

  function searchText() {
    var q = $("pwdQ");
    return q ? String(q.value || "").trim().toLowerCase() : "";
  }

  function onPayload(p) {
    if (Array.isArray(p.entries)) H.S.entries = p.entries;
    if (typeof p.available === "boolean") H.S.available = p.available;
    if (typeof p.pwdError === "string") H.S.pwdError = p.pwdError;
    if (p.editorResult) {
      if (p.editorResult.ok) {
        if (H.S.modal && H.S.modal.type === "editor") H.closeModal({ silent: true });
      } else {
        showEditorError(p.editorResult.error || "Не удалось сохранить пароль");
      }
    }
    if (p.csvResult) {
      if (p.csvResult.ok) {
        if (H.S.modal && H.S.modal.type === "csv") H.closeModal({ silent: true });
      } else {
        showCsvError(p.csvResult.error || "Не удалось импортировать CSV");
      }
    }
    if (p.generated && typeof p.generated.value === "string") applyGenerated(p.generated.value);
    render();
  }

  function render() {
    var banner = $("pwdUnavailable");
    if (banner) {
      if (!H.S.available) {
        banner.style.display = "flex";
        var bt = $("pwdUnavailableText"); if (bt) bt.textContent = H.S.pwdError || "Хранилище паролей недоступно.";
      } else banner.style.display = "none";
    }
    var addBtn = $("pwdAddBtn"); if (addBtn) addBtn.disabled = !H.S.available;
    var csvBtn = $("pwdCsvBtn"); if (csvBtn) csvBtn.disabled = !H.S.available;
    var clrBtn = $("pwdClearBtn"); if (clrBtn) clrBtn.disabled = !H.S.available || !H.S.entries.length;
    renderList();
  }

  function renderList() {
    var list = $("pwdList"), countEl = $("pwdCount");
    if (!list) return;
    list.textContent = "";
    var all = H.S.entries || [];
    var q = searchText();
    var items = all.filter(function (e) {
      if (!q) return true;
      var hay = [e.title, e.origin, e.url, e.username, e.note].join(" ").toLowerCase();
      return hay.indexOf(q) >= 0;
    });
    countEl.textContent = q
      ? "Найдено: " + items.length + " из " + H.pluralCount(all.length, "записи", "записей", "записей")
      : (all.length ? H.pluralCount(all.length, "запись", "записи", "записей") + " в хранилище" : "");

    if (!items.length) {
      var em = el("div", "empty");
      if (!H.S.available) {
        em.appendChild(el("b", "", "Хранилище недоступно"));
        em.appendChild(document.createTextNode("Не удалось открыть зашифрованный файл. Проверьте права доступа к папке данных ASTRA."));
      } else if (all.length) {
        em.appendChild(el("b", "", "Ничего не найдено"));
        em.appendChild(document.createTextNode("Попробуйте изменить запрос."));
      } else {
        em.appendChild(el("b", "", "Паролей пока нет"));
        em.appendChild(document.createTextNode("Добавьте первый пароль, импортируйте CSV или перенесите данные из браузера на вкладке «Импорт данных»."));
      }
      list.appendChild(em);
      return;
    }

    items.forEach(function (e) {
      var card = el("div", "card pwd-card");
      var top = el("div", "ext-top");
      var host = H.hostOf(e.origin || e.url);
      top.appendChild(el("div", "glyph", H.letterOf(host || e.title)));

      var body = el("div", "ext-body");
      var nameRow = el("div", "ext-name");
      var titleText = e.title || host || "Без названия";
      var titleEl = el("span", "", titleText); titleEl.title = titleText;
      nameRow.appendChild(titleEl);
      var sb = sourceBadge(e.source);
      if (sb) nameRow.appendChild(el("span", "badge", sb));
      body.appendChild(nameRow);

      var userRow = el("div", "pwd-user");
      if (e.username) { userRow.textContent = e.username; }
      else { userRow.textContent = "без имени пользователя"; userRow.style.color = "var(--muted)"; }
      body.appendChild(userRow);

      var metaBits = [];
      if (e.origin || e.url) metaBits.push(e.origin || e.url);
      if (e.usedAt) metaBits.push("использован " + H.fmtAgo(e.usedAt));
      else if (e.updatedAt) metaBits.push("изменён " + H.fmtAgo(e.updatedAt));
      if (metaBits.length) body.appendChild(el("div", "pwd-origin", metaBits.join(" · ")));

      var secretRow = el("div", "pwd-secret");
      var isShown = !!revealed[e.id];
      var passEl = el("span", "pwd-pass" + (isShown ? "" : " masked"), isShown ? (e.password || "") : "••••••••••••");
      secretRow.appendChild(passEl);
      var noteBits = [];
      if (isShown) noteBits.push("длина: " + (e.password || "").length);
      if (e.createdAt && isShown) noteBits.push("создан " + H.fmtDate(e.createdAt));
      if (noteBits.length) secretRow.appendChild(el("span", "tag", noteBits.join(" · ")));
      body.appendChild(secretRow);

      if (e.note) body.appendChild(el("div", "pwd-note", e.note));
      top.appendChild(body);

      var actions = el("div", "pwd-actions");
      var eye = H.iconBtn(isShown ? "eyeoff" : "eye", isShown ? "Скрыть пароль" : "Показать пароль", isShown ? "on" : "", function () {
        revealed[e.id] = !revealed[e.id];
        renderList();
      });
      actions.appendChild(eye);
      actions.appendChild(H.iconBtn("user", "Скопировать логин", "", function () {
        if (!e.username) { H.showToast("У записи не указан логин", "error"); return; }
        H.copyText(e.username);
      }));
      actions.appendChild(H.copyBtn("Скопировать пароль", function () { return e.password || ""; }));
      actions.appendChild(H.iconBtn("edit", "Изменить", "", function () { openEditor(e); }));
      actions.appendChild(H.iconBtn("trash", "Удалить", "danger", function () {
        H.confirmModal("Удалить пароль?",
          (e.username ? e.username + " · " : "") + (e.origin || e.title || "") + "\nЗапись будет удалена из хранилища без возможности восстановления.",
          "Удалить", function () { act("pwdDelete", { id: e.id }); });
      }));
      top.appendChild(actions);
      card.appendChild(top);
      list.appendChild(card);
    });
  }

  // ── editor modal ──────────────────────────────────────────
  function openEditor(entry) {
    H.openModal({ type: "editor", id: entry ? entry.id : "", entry: entry || null });
  }

  function setFieldError(id, on) {
    var f = $(id); if (f) f.classList.toggle("err", !!on);
  }
  function showEditorError(text) {
    var e = $("edErr"); if (e) e.textContent = text || "";
    var btn = $("edSave"); if (btn && btn.tagName === "BUTTON") { btn.disabled = false; btn.textContent = "Сохранить"; }
  }
  function showCsvError(text) {
    var e = $("csvErr"); if (e) e.textContent = text || "";
    var btn = $("csvGo"); if (btn) { btn.disabled = false; btn.textContent = "Импортировать"; }
  }

  function strengthOf(v) {
    if (!v) return 0;
    var classes = 0;
    if (/[a-z]/.test(v)) classes++;
    if (/[A-Z]/.test(v)) classes++;
    if (/[0-9]/.test(v)) classes++;
    if (/[^A-Za-z0-9]/.test(v)) classes++;
    var score = 0;
    if (v.length >= 8) score++;
    if (v.length >= 12) score++;
    if (v.length >= 16) score++;
    if (classes >= 3 && v.length >= 10) score++;
    if (v.length < 8) score = Math.min(score, 1);
    return Math.min(4, score);
  }
  function updateStrength() {
    var inp = $("edPass"); if (!inp) return;
    var v = inp.value || "";
    var score = strengthOf(v);
    var bar = $("edStrengthBar"), txt = $("edStrengthText");
    if (bar) bar.style.width = (v ? [14, 30, 54, 78, 100][score] : 0) + "%";
    if (txt) txt.textContent = !v ? "" : ["Слишком короткий", "Слабый пароль", "Средний пароль", "Надёжный пароль", "Отличный пароль"][score] + " · " + v.length + " " + H.plural(v.length, "символ", "символа", "символов");
  }

  function localGenerate(length, symbols) {
    var lower = "abcdefghijkmnopqrstuvwxyz", upper = "ABCDEFGHJKLMNPQRSTUVWXYZ", digits = "23456789", sym = "!@#$%^&*-_=+?";
    var pools = [lower, upper, digits]; if (symbols) pools.push(sym);
    var all = pools.join(""), out = [];
    var arr = new Uint32Array(length + 16);
    (window.crypto || window.msCrypto).getRandomValues(arr);
    pools.forEach(function (p, i) { out.push(p.charAt(arr[i] % p.length)); });
    var j = pools.length;
    while (out.length < length) { out.push(all.charAt(arr[j % arr.length] % all.length)); j++; }
    for (var k = out.length - 1; k > 0; k--) {
      var r = arr[(k + 5) % arr.length] % (k + 1);
      var t = out[k]; out[k] = out[r]; out[r] = t;
    }
    return out.join("");
  }

  function applyGenerated(value) {
    if (!value) return;
    if (H.S.modal && H.S.modal.type === "editor") {
      var inp = $("edPass");
      if (inp) {
        inp.value = value;
        inp.type = "text";
        setFieldError("edPass", false);
        var eye = $("edEye");
        if (eye) { eye.textContent = ""; eye.appendChild(H.icon("eyeoff")); eye.title = "Скрыть пароль"; }
        updateStrength();
        H.showToast("Надёжный пароль сгенерирован");
      }
    }
  }

  function submitEditor() {
    var url = ($("edUrl").value || "").trim();
    var user = ($("edUser").value || "").trim();
    var pass = $("edPass").value || "";
    var title = ($("edTitle").value || "").trim();
    var note = ($("edNote").value || "").trim();
    var err = $("edErr"); if (err) err.textContent = "";
    setFieldError("edUrl", false); setFieldError("edPass", false);
    if (!url) { if (err) err.textContent = "Укажите адрес сайта или ссылку"; setFieldError("edUrl", true); $("edUrl").focus(); return; }
    if (!pass) { if (err) err.textContent = "Введите пароль"; setFieldError("edPass", true); $("edPass").focus(); return; }
    if (user.length > 256) { if (err) err.textContent = "Логин слишком длинный"; setFieldError("edUser", true); $("edUser").focus(); return; }
    if (title.length > 120) title = title.slice(0, 120);
    if (note.length > 500) note = note.slice(0, 500);
    var btn = $("edSave"); if (btn) { btn.disabled = true; btn.textContent = "Сохранение…"; }
    act("pwdSave", { id: H.S.modal && H.S.modal.id || "", url: url, username: user, password: pass, title: title, note: note });
  }

  function addClose(card) {
    var x = el("button", "x-close"); x.type = "button"; x.title = "Закрыть (Esc)"; x.setAttribute("aria-label", "Закрыть");
    x.appendChild(H.icon("x"));
    x.addEventListener("click", function () { H.closeModal(); });
    card.appendChild(x);
  }

  H.modalBuilders.editor = function (card, m) {
    var e = m.entry || {};
    addClose(card);
    card.appendChild(el("h2", "", m.id ? "Изменить пароль" : "Новый пароль"));
    card.appendChild(el("div", "m-sub", "Хранится только на этом компьютере в зашифрованном виде."));

    // Сайт
    var f1 = el("div", "field");
    var l1 = el("label", "", "Сайт или ссылка"); l1.setAttribute("for", "edUrl"); f1.appendChild(l1);
    var iUrl = el("input", "input"); iUrl.id = "edUrl"; iUrl.type = "text"; iUrl.autocomplete = "off"; iUrl.spellcheck = false;
    iUrl.placeholder = "example.com или https://example.com/login"; iUrl.value = e.url || e.origin || "";
    iUrl.setAttribute("data-autofocus", "");
    iUrl.addEventListener("input", function () { setFieldError("edUrl", false); });
    iUrl.addEventListener("keydown", function (ev) { if (ev.key === "Enter") { ev.preventDefault(); submitEditor(); } });
    f1.appendChild(iUrl);
    f1.appendChild(el("div", "fhint", "Можно указать просто домен — пароль будет предлагаться на этом сайте и его поддоменах."));
    card.appendChild(f1);

    // Название + логин
    var row = el("div", "row2");
    var f2 = el("div", "field");
    var l2 = el("label", "", "Название (необязательно)"); l2.setAttribute("for", "edTitle"); f2.appendChild(l2);
    var iTitle = el("input", "input"); iTitle.id = "edTitle"; iTitle.type = "text"; iTitle.autocomplete = "off"; iTitle.placeholder = "Например, Личная почта"; iTitle.value = e.title && e.title !== H.hostOf(e.origin) ? e.title : "";
    iTitle.addEventListener("keydown", function (ev) { if (ev.key === "Enter") { ev.preventDefault(); submitEditor(); } });
    f2.appendChild(iTitle); row.appendChild(f2);
    var f3 = el("div", "field");
    var l3 = el("label", "", "Логин или e-mail"); l3.setAttribute("for", "edUser"); f3.appendChild(l3);
    var iUser = el("input", "input"); iUser.id = "edUser"; iUser.type = "text"; iUser.autocomplete = "off"; iUser.spellcheck = false; iUser.placeholder = "name@example.com"; iUser.value = e.username || "";
    iUser.addEventListener("keydown", function (ev) { if (ev.key === "Enter") { ev.preventDefault(); submitEditor(); } });
    f3.appendChild(iUser); row.appendChild(f3);
    card.appendChild(row);

    // Пароль
    var f4 = el("div", "field");
    var l4 = el("label", "", "Пароль"); l4.setAttribute("for", "edPass"); f4.appendChild(l4);
    var wrap = el("div", "pass-wrap");
    var iPass = el("input", "input mono"); iPass.id = "edPass"; iPass.type = "password"; iPass.autocomplete = "new-password"; iPass.spellcheck = false; iPass.value = e.password || "";
    iPass.addEventListener("input", function () { setFieldError("edPass", false); updateStrength(); });
    iPass.addEventListener("keydown", function (ev) { if (ev.key === "Enter") { ev.preventDefault(); submitEditor(); } });
    wrap.appendChild(iPass);
    var eye = H.iconBtn("eye", "Показать пароль", "", function (btn) {
      var show = iPass.type === "password";
      iPass.type = show ? "text" : "password";
      btn.textContent = ""; btn.appendChild(H.icon(show ? "eyeoff" : "eye"));
      btn.title = show ? "Скрыть пароль" : "Показать пароль";
    });
    eye.id = "edEye"; wrap.appendChild(eye);
    var gen = el("button", "btn btn-accent"); gen.type = "button"; gen.id = "edGen"; gen.title = "Сгенерировать надёжный пароль";
    gen.appendChild(H.icon("wand")); gen.appendChild(el("span", "", "Создать"));
    gen.addEventListener("click", function () {
      var lenEl = $("edLen"), symEl = $("edSym");
      if (lenEl) genOpts.length = Math.max(8, Math.min(64, parseInt(lenEl.value, 10) || 20));
      if (symEl) genOpts.symbols = !!symEl.checked;
      if (H.HAS_HOST) act("pwdGenerate", { length: genOpts.length, symbols: genOpts.symbols });
      else applyGenerated(localGenerate(genOpts.length, genOpts.symbols));
    });
    wrap.appendChild(gen);
    f4.appendChild(wrap);
    var genRow = el("div", "gen-row");
    var lblLen = el("label", "", "Длина");
    var sel = el("select", "input"); sel.id = "edLen";
    [12, 16, 20, 24, 32].forEach(function (n) {
      var o = el("option", "", String(n)); o.value = String(n); if (n === genOpts.length) o.selected = true; sel.appendChild(o);
    });
    lblLen.appendChild(sel); genRow.appendChild(lblLen);
    var lblSym = el("label", "");
    var chk = el("input"); chk.type = "checkbox"; chk.id = "edSym"; chk.checked = genOpts.symbols;
    lblSym.appendChild(chk); lblSym.appendChild(document.createTextNode("символы (!@#$%…)"));
    genRow.appendChild(lblSym);
    genRow.appendChild(el("span", "fhint", "Пароль вписывается в форму и сохраняется в хранилище."));
    f4.appendChild(genRow);
    var st = el("div", "strength"); var stBar = el("span"); stBar.id = "edStrengthBar"; st.appendChild(stBar); f4.appendChild(st);
    var stTxt = el("div", "strength-text"); stTxt.id = "edStrengthText"; f4.appendChild(stTxt);
    card.appendChild(f4);

    // Заметка
    var f5 = el("div", "field");
    var l5 = el("label", "", "Заметка (необязательно)"); l5.setAttribute("for", "edNote"); f5.appendChild(l5);
    var iNote = el("textarea", "input"); iNote.id = "edNote"; iNote.rows = 2; iNote.placeholder = "Дополнительная информация"; iNote.value = e.note || "";
    f5.appendChild(iNote);
    card.appendChild(f5);

    var err = el("div", "form-err"); err.id = "edErr";
    card.appendChild(err);

    var actions = el("div", "modal-actions");
    actions.appendChild(el("span", "hint", "Ctrl+Enter — сохранить"));
    var cancel = el("button", "btn", "Отмена"); cancel.type = "button";
    cancel.addEventListener("click", function () { H.closeModal({ silent: true }); });
    var save = el("button", "btn btn-accent", "Сохранить"); save.type = "button"; save.id = "edSave"; save.setAttribute("data-primary", "");
    save.addEventListener("click", submitEditor);
    actions.appendChild(cancel); actions.appendChild(save);
    card.appendChild(actions);

    updateStrength();
    setTimeout(function () { try { iUrl.focus(); iUrl.select(); } catch (x) {} }, 40);
  };

  // ── CSV modal ─────────────────────────────────────────────
  function submitCsv() {
    var ta = $("csvText"); if (!ta) return;
    var text = ta.value || "";
    var err = $("csvErr"); if (err) err.textContent = "";
    if (!text.trim()) { if (err) err.textContent = "Вставьте содержимое CSV-файла или выберите файл"; ta.focus(); return; }
    var btn = $("csvGo"); if (btn) { btn.disabled = true; btn.textContent = "Импорт…"; }
    act("pwdImportCsv", { text: text });
  }

  H.modalBuilders.csv = function (card) {
    addClose(card);
    card.appendChild(el("h2", "", "Импорт паролей из CSV"));
    card.appendChild(el("div", "m-sub", "Поддерживаются экспорты Chrome, Edge, Firefox, Bitwarden-подобные таблицы. Зашифрованные CSV не поддерживаются."));
    var f = el("div", "field");
    var l = el("label", "", "Содержимое CSV"); l.setAttribute("for", "csvText"); f.appendChild(l);
    var ta = el("textarea", "input mono"); ta.id = "csvText"; ta.rows = 8; ta.spellcheck = false; ta.style.minHeight = "160px";
    ta.placeholder = "name,url,username,password,note\nПочта,https://mail.example.com,user@example.com,пароль,заметка";
    f.appendChild(ta);
    var row = el("div", "gen-row");
    var fileBtn = el("button", "btn btn-sm"); fileBtn.type = "button"; fileBtn.textContent = "Выбрать CSV-файл…";
    var fileInp = el("input"); fileInp.type = "file"; fileInp.accept = ".csv,.txt,text/csv,text/plain"; fileInp.hidden = true;
    fileBtn.addEventListener("click", function () { fileInp.click(); });
    fileInp.addEventListener("change", function () {
      var file = fileInp.files && fileInp.files[0];
      try { fileInp.value = ""; } catch (e) {}
      if (!file) return;
      if (file.size > 20 * 1024 * 1024) { if ($("csvErr")) $("csvErr").textContent = "Файл больше 20 МБ"; return; }
      var r = new FileReader();
      r.onload = function () { ta.value = String(r.result || ""); var er = $("csvErr"); if (er) er.textContent = ""; };
      r.onerror = function () { if ($("csvErr")) $("csvErr").textContent = "Не удалось прочитать файл"; };
      r.readAsText(file, "utf-8");
    });
    row.appendChild(fileBtn); row.appendChild(fileInp);
    row.appendChild(el("span", "fhint", "Столбцы: url, username, password, name, note (порядок и регистр не важны)."));
    f.appendChild(row);
    card.appendChild(f);
    var err = el("div", "form-err"); err.id = "csvErr"; card.appendChild(err);
    var actions = el("div", "modal-actions");
    var cancel = el("button", "btn", "Отмена"); cancel.type = "button";
    cancel.addEventListener("click", function () { H.closeModal({ silent: true }); });
    var go = el("button", "btn btn-accent", "Импортировать"); go.type = "button"; go.id = "csvGo"; go.setAttribute("data-primary", "");
    go.addEventListener("click", submitCsv);
    actions.appendChild(cancel); actions.appendChild(go);
    card.appendChild(actions);
    setTimeout(function () { try { ta.focus(); } catch (e) {} }, 40);
  };

  function init() {
    var add = $("pwdAddBtn"); if (add) add.addEventListener("click", function () { openEditor(null); });
    var csv = $("pwdCsvBtn"); if (csv) csv.addEventListener("click", function () { H.openModal({ type: "csv" }); });
    var clr = $("pwdClearBtn"); if (clr) clr.addEventListener("click", function () {
      if (!H.S.entries.length) return;
      H.confirmModal("Очистить хранилище паролей?",
        "Все сохранённые пароли (" + H.S.entries.length + ") будут удалены без возможности восстановления.",
        "Удалить все", function () { act("pwdClearAll"); });
    });
    var q = $("pwdQ"); if (q) q.addEventListener("input", function () { renderList(); });
    render();
  }

  function renderToggles() {
    H.renderToggles($("pwdToggles"), [
      { key: "passwordAutofill", label: "Автозаполнение паролей", hint: "Предлагать сохранённые логины в полях входа на сайтах" },
      { key: "passwordSavePrompt", label: "Предлагать сохранять пароли", hint: "Показывать подсказку после успешного входа" }
    ]);
  }

  H.register("passwords", { init: init, onPayload: onPayload, renderToggles: renderToggles });
})();
