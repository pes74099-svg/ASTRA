namespace Astra.Services;

/// <summary>
/// Скрипты, внедряемые WebView2 перед загрузкой документа.
/// 1) Горячие клавиши браузера. 2) Щит попапов. 3) Ранний сторож паузы YouTube.
/// 4) Перевод страницы, режим чтения, поиск по странице, тосты.
/// </summary>
public static class BrowserScripts
{
    public const string InitScript = """
(function () {
  "use strict";

  var IS_TOP = false;
  try { IS_TOP = window.top === window; } catch (_) { IS_TOP = false; }

  /* ── 1. Горячие клавиши (только верхний документ) ── */
  try {
    if (IS_TOP && !window.__astraKeys) {
      window.__astraKeys = true;
      window.addEventListener("keydown", function (e) {
        if (!e.isTrusted) return;
        if (window.__astraRegionActive) return;
        if ((e.key === "F2" || e.code === "F2") && !e.ctrlKey && !e.altKey && !e.metaKey) {
          e.preventDefault();
          e.stopPropagation();
          try { window.chrome.webview.postMessage({ type: "shortcut", action: "quickcommands" }); } catch (_) {}
          return;
        }
        if ((e.key === "F11" || e.code === "F11") && !e.ctrlKey && !e.altKey && !e.metaKey) {
          e.preventDefault();
          e.stopPropagation();
          try { window.chrome.webview.postMessage({ type: "shortcut", action: "fullscreen" }); } catch (_) {}
          return;
        }
        if (e.ctrlKey && e.altKey && !e.metaKey && !e.shiftKey && (e.key || "").toLowerCase() === "r") {
          e.preventDefault();
          e.stopPropagation();
          try { window.chrome.webview.postMessage({ type: "shortcut", action: "reader" }); } catch (_) {}
          return;
        }
        if (!e.ctrlKey || e.altKey || e.metaKey) return;
        var k = (e.key || "").toLowerCase();
        var action = null;
        if (e.shiftKey) {
          if (k === "p") {
            // Мини-плеер запрашивается прямо из жеста клавиатуры: requestPictureInPicture требует активации пользователя.
            e.preventDefault();
            e.stopPropagation();
            try { if (window.__astraPipWithToast) window.__astraPipWithToast(); } catch (_) {}
            return;
          }
          if (k === "b") action = "togglebookmarks";
          else if (k === "e") action = "verticaltabs";
          else if (k === "l") action = "readlater";
          else if (k === "n") action = "privatenewtab";
          else if (k === "t") action = "reopentab";
          else if (k === "a") action = "tabsearch";
          else if (k === "s") action = "screenshot";
          else if (k === "x") action = "splitview";
          else if (k === "m") action = "myflow";
          else if (k === "r" || k === "f5") action = "hardreload";
          else if (k === "delete") action = "cleardata";
          else if (k === "u") action = "videospeed";
          else if (k === "k") action = "workspaces";
          else if (k === "o") action = "readaloud";
          else if (k === "tab") action = "prevtab";
          else if (k === "4" || e.code === "Digit4") action = "regionshot";
        } else {
          if (k === "t") action = "newtab";
          else if (k === "w") action = "closetab";
          else if (k === "l") action = "focusaddr";
          else if (k === "h") action = "history";
          else if (k === "b") action = "sidebar";
          else if (k === "j") action = "downloads";
          else if (k === "d") action = "bookmark";
          else if (k === "f") action = "find";
          else if (k === "s") action = "savepage";
          else if (k === "k") action = "quickcommands";
          else if (k === "p") action = "print";
          else if (k === "f5") action = "hardreload";
          else if (k === "+" || k === "=") action = "zoomin";
          else if (k === "-" || k === "_") action = "zoomout";
          else if (k === "0") action = "zoomreset";
          if (k === "tab") action = e.shiftKey ? "prevtab" : "nexttab";
        }
        if (!action) return;
        e.preventDefault();
        e.stopPropagation();
        try { window.chrome.webview.postMessage({ type: "shortcut", action: action }); } catch (_) {}
      }, true);
    }
  } catch (_) {}

  /* ── 1b. Цель правого клика (картинка/ссылка) для контекстного меню ASTRA ── */
  try {
    if (!window.__astraCtxTap) {
      window.__astraCtxTap = true;
      window.addEventListener("contextmenu", function (e) {
        try {
          var t = e.target;
          var img = "", link = "";
          if (t && t.closest) {
            var im = t.closest("img");
            if (im) {
              img = im.currentSrc || im.src || "";
              if (!img && im.getAttribute) img = im.getAttribute("src") || "";
              if (img && img.length < 400000 && !/^(https?:|data:|blob:)/i.test(img)) {
                try { img = new URL(img, location.href).href; } catch (_) {}
              }
            }
            var a = t.closest("a[href]");
            if (a && a.href && /^https?:/i.test(a.href)) link = a.href;
          }
          window.__astraCtxTarget = { img: img || "", link: link || "" };
        } catch (_) { window.__astraCtxTarget = null; }
      }, true);
    }
  } catch (_) {}

  /* ── 2. Щит попапов ── */
  try {
    if (!window.__astraPopupGuard) {
      window.__astraPopupGuard = true;
      var realOpen = typeof window.open === "function" ? window.open : null;
      // Собственный учёт доверенного ввода: navigator.userActivation в WebView2 может
      // сообщать isActive=true даже на только что открытой странице без действий пользователя.
      var lastGesture = -1e9;
      ["pointerdown", "mousedown", "pointerup", "mouseup", "touchstart", "touchend", "click", "keydown", "keyup"].forEach(function (t) {
        window.addEventListener(t, function (e) { if (e && e.isTrusted) lastGesture = performance.now(); }, true);
      });

      function makeStub() {
        var loc = {
          href: "about:blank", protocol: "about:", host: "", hostname: "", pathname: "blank",
          search: "", hash: "", origin: "null",
          replace: function () {}, assign: function () {}, reload: function () {},
          toString: function () { return "about:blank"; }
        };
        var doc = {
          write: function () {}, writeln: function () {}, open: function () { return doc; }, close: function () {},
          body: { appendChild: function () {}, removeChild: function () {}, style: {}, innerHTML: "" },
          documentElement: { style: {} },
          head: { appendChild: function () {} },
          createElement: function () { return { style: {}, setAttribute: function () {}, appendChild: function () {} }; },
          getElementById: function () { return null; },
          querySelector: function () { return null; },
          addEventListener: function () {}, removeEventListener: function () {}
        };
        var stub = {
          closed: false, name: "", focus: function () {}, blur: function () {},
          close: function () { this.closed = true; },
          moveTo: function () {}, resizeTo: function () {}, scrollTo: function () {},
          postMessage: function () {}, addEventListener: function () {}, removeEventListener: function () {},
          frames: null, self: null, top: null, parent: null, opener: null, document: doc
        };
        try { Object.defineProperty(stub, "location", { get: function () { return loc; }, set: function () {} }); }
        catch (_) { stub.location = loc; }
        return stub;
      }

      function isAboutBlank(u) {
        return u === undefined || u === null || u === "" || /^about:blank(?:[?#].*)?$/i.test(String(u));
      }

      window.open = function (url, name, features) {
        try {
          var su = String(url === undefined ? "" : url);
          // about:blank всегда отдаём безопасной заглушке.
          if (isAboutBlank(su)) return makeStub();
          // Открываем реальное окно только сразу после доверенного жеста пользователя
          // (клик/тап/клавиша в этом же фрейме). Иначе — заглушка, а не null: скрипты
          // плееров (в т.ч. во фреймах Cinemar/Kinogo) часто вызывают window.open(...)
          // и сразу обращаются к результату — null приводил к исключению и «залипанию».
          if (performance.now() - lastGesture > 1500) return makeStub();
          var w = realOpen ? realOpen.apply(window, arguments) : null;
          return w || makeStub();
        } catch (_) {
          return makeStub();
        }
      };
    }
  } catch (_) {}

  /* ── 3. Ранний сторож паузы YouTube ── */
  try {
    var h = location.hostname.toLowerCase();
    if (IS_TOP && (h === "youtube.com" || /\.youtube\.com$/.test(h)) && !window.__astraYtGuard) {
      window.__astraYtGuard = true;
      var sawPlayback = false, playbackStart = 0, lastTrusted = -1e9, guardPlay = false, resumeTimer = 0, resumeFor = null, resumeCount = 0, guardTimer = 0;

      function nowMs() { return performance.now(); }
      function isAd() {
        var p = document.querySelector(".html5-video-player");
        return !!(p && (p.classList.contains("ad-showing") || p.classList.contains("ad-interrupting")));
      }
      function mainVideo() {
        var list = document.querySelectorAll("video");
        var best = null, bestArea = 0;
        for (var i = 0; i < list.length; i++) {
          var r = list[i].getBoundingClientRect();
          var a = r.width * r.height;
          if (a > bestArea) { bestArea = a; best = list[i]; }
        }
        return best;
      }
      function isNearEnd(v) {
        return v.ended || (isFinite(v.duration) && v.duration > 0 && v.currentTime >= v.duration - 0.35);
      }
      ["pointerdown", "mousedown", "pointerup", "mouseup", "touchstart", "touchend", "click", "keydown", "keyup", "input", "change", "wheel"].forEach(function (t) {
        window.addEventListener(t, function (e) { if (e && e.isTrusted) lastTrusted = nowMs(); }, true);
      });

      document.addEventListener("play", function (e) {
        var v = e.target;
        if (!v || v.tagName !== "VIDEO") return;
        if (guardPlay || isAd()) return;
        sawPlayback = true;
        playbackStart = nowMs();
        resumeCount = 0;
        startGuard();
      }, true);

      // Сторож запуска только на первые секунды после старта воспроизведения и сам
      // останавливается: в простое и в скрытой вкладке таймер не тикает.
      function guardTick() {
        guardTimer = 0;
        if (!sawPlayback || document.hidden || guardPlay) return;
        var t = nowMs();
        if (t - playbackStart > 3600) return;
        if (t - lastTrusted >= 1500 && resumeCount < 2 && !isAd()) {
          var v = mainVideo();
          if (v && v.paused && !isNearEnd(v) && v.currentTime > 0.03) scheduleResume(v);
        }
        if (sawPlayback && !guardPlay && !document.hidden) guardTimer = setTimeout(guardTick, 450);
      }
      function startGuard() {
        if (guardTimer) return;
        guardTimer = setTimeout(guardTick, 450);
      }
      document.addEventListener("visibilitychange", function () {
        if (!document.hidden && sawPlayback && !guardPlay && nowMs() - playbackStart <= 3600) startGuard();
      });

      function scheduleResume(v) {
        // Не больше двух попыток авто-возобновления за один запуск воспроизведения:
        // если сайт/пользователь снова поставил паузу, уважаем это решение.
        if (resumeCount >= 2) return;
        if (nowMs() - lastTrusted < 1200) return;
        resumeFor = v;
        if (resumeTimer) return;
        resumeTimer = setTimeout(function () {
          resumeTimer = 0;
          var vv = resumeFor;
          resumeFor = null;
          if (!vv || !vv.paused) return;
          if (document.hidden || document.visibilityState !== "visible") return;
          if (isAd() || isNearEnd(vv)) return;
          if (nowMs() - lastTrusted < 1200) return;
          if (resumeCount >= 2) return;
          resumeCount++;
          guardPlay = true;
          try {
            var p = vv.play();
            if (p && typeof p.catch === "function") p.catch(function () {});
          } catch (_) {}
          setTimeout(function () { guardPlay = false; }, 150);
        }, 200);
      }

      document.addEventListener("pause", function (e) {
        var v = e.target;
        if (!v || v.tagName !== "VIDEO") return;
        var t = nowMs();
        // Доверенный ввод (клик по плееру, пробел, тап, перетаскивание) — осознанная пауза.
        if (t - lastTrusted < 1200) { sawPlayback = false; return; }
        if (!sawPlayback) return;
        if (t - playbackStart > 3500) return;
        if (document.hidden || document.visibilityState !== "visible") return;
        if (isAd() || isNearEnd(v)) return;
        if (v !== mainVideo()) return;
        scheduleResume(v);
      }, true);
    }
  } catch (_) {}

  /* ── 3a. YouTube: вырезаем рекламу из ответов плеера и ленты ── */
  try {
    var ytNetHost = location.hostname.toLowerCase();
    if (IS_TOP && (ytNetHost === "youtube.com" || /\.youtube\.com$/.test(ytNetHost)) && !window.__astraYtNet) {
      window.__astraYtNet = true;

      var YT_AD_KEYS = {
        adPlacements: 1, playerAds: 1, adSlots: 1, adBreakHeartbeatParams: 1,
        adBreakParams: 1, adParams: 1, adPodInfo: 1, adBreakServiceParams: 1, adSafetyReason: 1,
        adSlotRenderer: 1, adBreakRenderer: 1,
        promotedVideoRenderer: 1, compactPromotedVideoRenderer: 1,
        promotedSparklesWebRenderer: 1, promotedSparklesTextRenderer: 1,
        displayAdRenderer: 1, upsellDialogRenderer: 1, enforcementMessageViewModel: 1
      };
      function ytIsPlayerUrl(u) {
        u = String(u || "");
        return u.indexOf("/youtubei/v1/player") >= 0 ||
               u.indexOf("/youtubei/v1/get_watch") >= 0 ||
               u.indexOf("/youtubei/v1/tenx_player") >= 0 ||
               u.indexOf("/youtubei/v1/next") >= 0 ||
               u.indexOf("/youtubei/v1/reel/") >= 0;
      }
      // Запросы плеера, в тело которых можно добавить isInlinePlaybackNoAd (только если
      // contentPlaybackContext уже есть в теле — структуру не выдумываем).
      var ytPlayerReqRe = /\/youtubei\/v1\/(?:player|get_watch|tenx_player)(?:\?|$)/;
      function ytAnnotatePlayerBody(body) {
        if (typeof body !== "string" || !body || body.indexOf("contentPlaybackContext") === -1) return null;
        try {
          var data = JSON.parse(body);
          if (!data || typeof data !== "object") return null;
          var pc = (data.playbackContext && data.playbackContext.contentPlaybackContext) || data.contentPlaybackContext;
          if (!pc || typeof pc !== "object" || pc.isInlinePlaybackNoAd === true) return null;
          pc.isInlinePlaybackNoAd = true;
          return JSON.stringify(data);
        } catch (_) { return null; }
      }
      function ytStripAds(node, depth, budget) {
        if (!node || typeof node !== "object" || depth > 12 || budget.n > 20000) return false;
        budget.n++;
        var changed = false;
        if (Array.isArray(node)) {
          for (var i = 0; i < node.length; i++) {
            if (node[i] && typeof node[i] === "object" && ytStripAds(node[i], depth + 1, budget)) changed = true;
          }
          return changed;
        }
        for (var k in YT_AD_KEYS) {
          if (Object.prototype.hasOwnProperty.call(node, k)) {
            try { delete node[k]; changed = true; } catch (_) {}
          }
        }
        for (var key in node) {
          if (YT_AD_KEYS[key]) continue;
          var child = null;
          try { child = node[key]; } catch (_) { continue; }
          if (child && typeof child === "object" && ytStripAds(child, depth + 1, budget)) changed = true;
        }
        return changed;
      }
      function ytPatchJsonText(text) {
        try {
          var data = JSON.parse(text);
          if (!ytStripAds(data, 0, { n: 0 })) return null;
          return JSON.stringify(data);
        } catch (_) { return null; }
      }

      // 1) ytInitialPlayerResponse из HTML: чистим до того, как его прочитает плеер.
      try {
        var ytInitPlayerResponse;
        Object.defineProperty(window, "ytInitialPlayerResponse", {
          configurable: true,
          enumerable: false,
          get: function () { return ytInitPlayerResponse; },
          set: function (value) {
            try { if (value && typeof value === "object") ytStripAds(value, 0, { n: 0 }); } catch (_) {}
            ytInitPlayerResponse = value;
          }
        });
      } catch (_) {}
      // 1b) ytInitialData из HTML: убираем рекламные слоты и промо-блоки из ленты и поиска.
      try {
        var ytInitData;
        Object.defineProperty(window, "ytInitialData", {
          configurable: true,
          enumerable: false,
          get: function () { return ytInitData; },
          set: function (value) {
            try { if (value && typeof value === "object") ytStripAds(value, 0, { n: 0 }); } catch (_) {}
            ytInitData = value;
          }
        });
      } catch (_) {}

      // 2) fetch(): чистим ответы /youtubei/v1/player, /get_watch, /tenx_player, /next и /reel.
      try {
        if (typeof window.fetch === "function" && !window.__astraYtFetchPatch) {
          window.__astraYtFetchPatch = true;
          var ytOrigFetch = window.fetch;
          window.fetch = function (input, init) {
            var url = "";
            try { url = typeof input === "string" ? input : ((input && input.url) || ""); } catch (_) {}
            var args = arguments;
            try {
              // Исходящий сигнал «без рекламы»: сервер сам не отдаёт рекламные вставки.
              if (init && typeof init === "object" && typeof init.body === "string" && ytPlayerReqRe.test(url)) {
                var rewrittenBody = ytAnnotatePlayerBody(init.body);
                if (rewrittenBody !== null) {
                  var initCopy = {};
                  for (var ik in init) { try { initCopy[ik] = init[ik]; } catch (_) {} }
                  initCopy.body = rewrittenBody;
                  args = [input, initCopy];
                }
              }
            } catch (_) {}
            var result = ytOrigFetch.apply(this, args);
            if (!ytIsPlayerUrl(url)) return result;
            return result.then(function (resp) {
              try {
                if (!resp || !resp.ok) return resp;
                return resp.clone().text().then(function (text) {
                  var patched = ytPatchJsonText(text);
                  if (patched === null) return resp;
                  var headers = new Headers(resp.headers);
                  try { headers.delete("content-length"); headers.delete("content-encoding"); } catch (_) {}
                  var out = new Response(patched, { status: resp.status, statusText: resp.statusText, headers: headers });
                  try { Object.defineProperty(out, "url", { value: resp.url || url }); } catch (_) {}
                  return out;
                }).catch(function () { return resp; });
              } catch (_) { return resp; }
            });
          };
        }
      } catch (_) {}

      // 3) XMLHttpRequest: YouTube местами грузит player через XHR.
      try {
        var ytXhrProto = window.XMLHttpRequest && XMLHttpRequest.prototype;
        if (ytXhrProto && !ytXhrProto.__astraYtXhrPatch) {
          var ytXhrOpen = ytXhrProto.open;
          ytXhrProto.open = function (method, url) {
            try { this.__astraYtUrl = String(url || ""); } catch (_) {}
            return ytXhrOpen.apply(this, arguments);
          };
          if (!ytXhrProto.__astraYtSendPatch) {
            var ytXhrSend = ytXhrProto.send;
            ytXhrProto.send = function (body) {
              try {
                if (typeof body === "string" && ytPlayerReqRe.test(String(this.__astraYtUrl || ""))) {
                  var rewrittenSend = ytAnnotatePlayerBody(body);
                  if (rewrittenSend !== null) return ytXhrSend.call(this, rewrittenSend);
                }
              } catch (_) {}
              return ytXhrSend.apply(this, arguments);
            };
            try { Object.defineProperty(ytXhrProto, "__astraYtSendPatch", { value: true, configurable: true }); } catch (_) {}
          }
          var ytDescText = Object.getOwnPropertyDescriptor(ytXhrProto, "responseText");
          var ytDescResp = Object.getOwnPropertyDescriptor(ytXhrProto, "response");
          function ytXhrPatchedText(xhr, text) {
            try {
              if (xhr.readyState !== 4 || !ytIsPlayerUrl(xhr.__astraYtUrl)) return text;
              if (xhr.__astraYtSrcText === text && typeof xhr.__astraYtOutText === "string") return xhr.__astraYtOutText;
              var patched = ytPatchJsonText(text);
              xhr.__astraYtSrcText = text;
              xhr.__astraYtOutText = patched === null ? text : patched;
              return xhr.__astraYtOutText;
            } catch (_) { return text; }
          }
          if (ytDescText && ytDescText.get && ytDescText.configurable) {
            Object.defineProperty(ytXhrProto, "responseText", {
              configurable: true, enumerable: ytDescText.enumerable,
              get: function () {
                var text = ytDescText.get.call(this);
                try {
                  if (this.readyState !== 4 || !ytIsPlayerUrl(this.__astraYtUrl)) return text;
                  return ytXhrPatchedText(this, text);
                } catch (_) { return text; }
              }
            });
          }
          if (ytDescResp && ytDescResp.get && ytDescResp.configurable) {
            Object.defineProperty(ytXhrProto, "response", {
              configurable: true, enumerable: ytDescResp.enumerable,
              get: function () {
                var value = ytDescResp.get.call(this);
                try {
                  if (this.readyState !== 4 || !ytIsPlayerUrl(this.__astraYtUrl)) return value;
                  var type = this.responseType;
                  if (type === "json") {
                    if (value && typeof value === "object" && this.__astraYtJsonOut !== value) {
                      ytStripAds(value, 0, { n: 0 });
                      this.__astraYtJsonOut = value;
                    }
                    return value;
                  }
                  if ((type === "" || type === "text") && typeof value === "string") return ytXhrPatchedText(this, value);
                } catch (_) {}
                return value;
              }
            });
          }
          try { Object.defineProperty(ytXhrProto, "__astraYtXhrPatch", { value: true, configurable: true }); } catch (_) {}
        }
      } catch (_) {}
    }
  } catch (_) {}

  /* ── 3b. Пропуск рекламы YouTube ── */
  try {
    var ytAdsHost = location.hostname.toLowerCase();
    if (IS_TOP && (ytAdsHost === "youtube.com" || /\.youtube\.com$/.test(ytAdsHost)) && !window.__astraYtAds) {
      window.__astraYtAds = true;

      // Прячем рекламные блоки в ленте, на странице просмотра и баннеры поверх плеера.
      // Кнопку Skip не скрываем: её кликает скрипт, если реклама не поддалась перемотке.
      var ytAdCss = [
        "#masthead-ad",
        "ytd-ad-slot-renderer",
        "ytd-in-feed-ad-layout-renderer",
        "ytd-banner-promo-renderer",
        "ytd-statement-banner-renderer",
        "ytd-promoted-sparkles-web-renderer",
        "ytd-display-ad-renderer",
        "ytd-video-masthead-ad-v3-renderer",
        "ytd-primetime-promo-renderer",
        "ytd-companion-slot-renderer",
        "ytd-action-companion-ad-renderer",
        "ytd-player-legacy-desktop-watch-ads-renderer",
        "ytd-ads-engagement-panel-content-renderer",
        "ytd-engagement-panel-section-list-renderer[target-id=\"engagement-panel-ads\"]",
        "ytd-rich-item-renderer:has(ytd-ad-slot-renderer)",
        "ytd-rich-section-renderer:has(ytd-ad-slot-renderer)",
        "#player-ads",
        ".ytp-ad-overlay-container",
        ".ytp-ad-overlay-slot",
        ".ytp-ad-image-overlay",
        ".ytp-ad-text-overlay",
        ".ytp-ad-progress-list",
        ".ytp-ad-preview-container",
        ".ytp-ad-survey",
        ".ytp-ad-action-interstitial",
        "ytd-enforcement-message-view-model"
      ].join(",") + "{display:none!important;visibility:hidden!important}";

      function ytInjectAdCss() {
        try {
          if (document.hidden || !document.documentElement) return;
          if (document.getElementById("astra-yt-ads")) return;
          var st = document.createElement("style");
          st.id = "astra-yt-ads";
          st.textContent = ytAdCss;
          (document.head || document.documentElement).appendChild(st);
        } catch (_) {}
      }
      ytInjectAdCss();
      document.addEventListener("DOMContentLoaded", ytInjectAdCss, true);
      setInterval(ytInjectAdCss, 3000);

      // Кэшируем узел плеера: он живёт всю сессию SPA, а querySelector на каждом тике не нужен.
      var ytPlayerEl = null;
      function ytPlayer() {
        if (ytPlayerEl && ytPlayerEl.isConnected) return ytPlayerEl;
        ytPlayerEl = document.querySelector(".html5-video-player");
        return ytPlayerEl;
      }
      function ytIsAd() {
        var p = ytPlayer();
        return !!(p && (p.classList.contains("ad-showing") || p.classList.contains("ad-interrupting")));
      }
      function ytMainVideo() {
        var list = document.querySelectorAll("video");
        var best = null, bestArea = 0;
        for (var i = 0; i < list.length; i++) {
          var r = list[i].getBoundingClientRect();
          var a = r.width * r.height;
          if (a > bestArea) { bestArea = a; best = list[i]; }
        }
        return best;
      }
      function ytClickFirst(selectors) {
        for (var i = 0; i < selectors.length; i++) {
          var el = document.querySelector(selectors[i]);
          if (el && typeof el.click === "function") {
            try { el.click(); return true; } catch (_) {}
          }
        }
        return false;
      }
      function ytDismissEnforcement() {
        var enf = document.querySelector("ytd-enforcement-message-view-model");
        if (!enf) return false;
        try {
          var box = enf.closest("tp-yt-paper-dialog") || enf.closest("ytd-popup-container") || enf;
          if (box && box.parentNode) box.parentNode.removeChild(box);
        } catch (_) {}
        try {
          var v = ytMainVideo();
          if (v && v.paused) {
            var p = v.play();
            if (p && typeof p.catch === "function") p.catch(function () {});
          }
        } catch (_) {}
        return true;
      }

      var ytWasAd = false, ytSavedRate = null, ytSavedMuted = false, ytMuteSaved = false, ytTicks = 0, ytAdSeeked = false;
      function ytSkipTick() {
        if (document.hidden) return;
        ytTicks++;
        // Анти-блокировочное окно проверяем не каждый тик (реже читаем DOM).
        if ((ytTicks & 3) === 1) ytDismissEnforcement();
        var p = ytPlayer();
        var inAd = !!(p && (p.classList.contains("ad-showing") || p.classList.contains("ad-interrupting")));
        if (!inAd) {
          if (ytWasAd) {
            ytWasAd = false;
            ytAdSeeked = false;
            try {
              var v0 = ytMainVideo();
              if (v0) {
                if (ytSavedRate !== null) {
                  var restoreRate = ytSavedRate;
                  // Если пользователь выбрал скорость в ASTRA — она приоритетнее скорости до рекламы.
                  try {
                    if (window.__astraSpeedState && window.__astraSpeedTouched)
                      restoreRate = window.__astraSpeedState.rate || 1;
                  } catch (_) {}
                  if (Math.abs((v0.playbackRate || 1) - restoreRate) > 0.001) v0.playbackRate = restoreRate;
                }
                if (ytMuteSaved) v0.muted = ytSavedMuted;
              }
            } catch (_) {}
            ytSavedRate = null;
            ytMuteSaved = false;
          }
          return;
        }
        ytWasAd = true;
        var v = ytMainVideo();
        if (v) {
          try {
            // Ускорение до 16x: реклама досматривается за доли секунды и завершается
            // штатно (простое перематывание в конец YouTube иногда игнорирует).
            if (ytSavedRate === null) {
              var curRate = 1;
              try { curRate = (typeof v.playbackRate === "number" && v.playbackRate > 0) ? v.playbackRate : 1; } catch (_) { curRate = 1; }
              ytSavedRate = curRate;
            }
            if (v.playbackRate !== 16) v.playbackRate = 16;
            if (!ytMuteSaved) { ytSavedMuted = v.muted; ytMuteSaved = true; }
            if (!v.muted) v.muted = true;
            // Дополнительно один раз пробуем перемотать рекламный ролик к концу:
            // если YouTube не применяет seek, 16x всё равно завершает вставку быстро.
            if (!ytAdSeeked && isFinite(v.duration) && v.duration > 0.5) {
              if (v.currentTime < v.duration - 0.25) {
                try { v.currentTime = Math.max(0.01, v.duration - 0.1); } catch (_) {}
              }
              ytAdSeeked = true;
            }
          } catch (_) {}
          try {
            if (v.paused) {
              var pr = v.play();
              if (pr && typeof pr.catch === "function") pr.catch(function () {});
            }
          } catch (_) {}
        }
        ytClickFirst([
          ".ytp-ad-skip-button",
          ".ytp-ad-skip-button-modern",
          ".ytp-skip-ad-button",
          ".ytp-ad-skip-button-container button",
          "button[class*='ytp-ad-skip']",
          ".ytp-ad-overlay-close-button",
          ".ytp-ad-overlay-close-container"
        ]);
      }

      // Адаптивный опрос вместо вечного setInterval(250 мс): во время рекламы — быстро,
      // при обычном воспроизведении — редко, в простое и в скрытой вкладке — почти нет.
      var ytPollTimer = 0;
      function ytPollDelay() {
        var p = ytPlayer();
        var inAd = !!(p && (p.classList.contains("ad-showing") || p.classList.contains("ad-interrupting")));
        if (inAd) return 180;
        var v = ytMainVideo();
        if (v && (!v.paused || ytWasAd)) return 650;
        return 2500;
      }
      function ytPoll() {
        ytPollTimer = 0;
        if (document.hidden) return;
        ytSkipTick();
        ytPollTimer = setTimeout(ytPoll, ytPollDelay());
      }
      function ytWake() {
        if (document.hidden) return;
        if (ytPollTimer) { clearTimeout(ytPollTimer); ytPollTimer = 0; }
        ytSkipTick();
        ytPollTimer = setTimeout(ytPoll, ytPollDelay());
      }
      ["play", "playing", "loadedmetadata", "durationchange", "yt-navigate-finish", "yt-page-data-updated"].forEach(function (ev) {
        document.addEventListener(ev, ytWake, true);
      });
      document.addEventListener("visibilitychange", function () {
        if (document.hidden) {
          if (ytPollTimer) { clearTimeout(ytPollTimer); ytPollTimer = 0; }
        } else {
          ytWake();
        }
      });
      ytPollTimer = setTimeout(ytPoll, 800);
    }
  } catch (_) {}

  if (!IS_TOP) return;

  /* ── 4. Тост ── */
  window.__astraToast = function (message) {
    try {
      var old = document.getElementById("astra-toast");
      if (old && old.parentNode) old.parentNode.removeChild(old);
      var el = document.createElement("div");
      el.id = "astra-toast";
      el.textContent = String(message || "");
      el.style.cssText = "position:fixed;left:50%;bottom:54px;transform:translateX(-50%);z-index:2147483647;" +
        "background:#1c1a17;color:#f0ede6;border:1px solid #3a362f;border-radius:9px;padding:8px 14px;" +
        "font:12.5px 'Segoe UI Variable Text','Segoe UI',sans-serif;letter-spacing:.01em;pointer-events:none;" +
        "opacity:0;transition:opacity 180ms cubic-bezier(.2,.8,.2,1);white-space:nowrap;max-width:80vw;overflow:hidden;text-overflow:ellipsis;";
      (document.body || document.documentElement).appendChild(el);
      requestAnimationFrame(function () { el.style.opacity = "1"; });
      setTimeout(function () { el.style.opacity = "0"; setTimeout(function () { if (el.parentNode) el.parentNode.removeChild(el); }, 220); }, 1900);
    } catch (_) {}
  };

  /* ── 5. Поиск по странице ── */
  try {
    var findState = { q: "", index: 0, total: 0 };
    window.__astraFind = function (q, dir, fresh) {
      q = String(q || "");
      if (!q) {
        try { window.getSelection().removeAllRanges(); } catch (_) {}
        findState = { q: "", index: 0, total: 0 };
        return { count: 0, index: 0 };
      }
      if (fresh || findState.q !== q) {
        findState = { q: q, index: 0, total: 0 };
        try { window.getSelection().removeAllRanges(); } catch (_) {}
        try { window.scrollTo({ top: 0, behavior: "instant" }); } catch (_) { window.scrollTo(0, 0); }
      }
      var text = (document.body && (document.body.innerText || document.body.textContent)) || "";
      var lc = text.toLowerCase(), needle = q.toLowerCase();
      var total = 0, pos = 0;
      while (true) {
        var at = lc.indexOf(needle, pos);
        if (at < 0) break;
        total++; pos = at + Math.max(1, needle.length);
      }
      if (total === 0) {
        try { window.getSelection().removeAllRanges(); } catch (_) {}
        findState.total = 0; findState.index = 0;
        return { count: 0, index: 0 };
      }
      var found = false;
      if (fresh || findState.index === 0) {
        found = window.find(q, false, false, true, false, true, false);
        if (!found) { try { window.getSelection().removeAllRanges(); } catch (_) {} found = window.find(q, false, false, true, false, true, false); }
        findState.index = found ? 1 : 0;
      } else if (dir < 0) {
        found = window.find(q, false, true, true, false, true, false);
        findState.index = found ? (findState.index <= 1 ? total : findState.index - 1) : 0;
      } else {
        found = window.find(q, false, false, true, false, true, false);
        findState.index = found ? (findState.index >= total ? 1 : findState.index + 1) : 0;
      }
      findState.total = total;
      if (findState.index > total) findState.index = 1;
      return { count: total, index: findState.index };
    };
  } catch (_) {}

  /* ── 6. Режим чтения ── */
  try {
    window.__astraReaderAvailable = function () {
      var root = document.querySelector("article") || document.querySelector("main") || document.body;
      if (!root || document.getElementById("astra-reader")) return false;
      var ps = root.querySelectorAll("p");
      var total = 0, count = 0;
      for (var i = 0; i < ps.length && i < 80; i++) {
        var t = (ps[i].innerText || "").trim();
        if (t.length >= 40) { total += t.length; count++; }
      }
      return count >= 3 && total >= 320;
    };

    var readerCfg = { theme: "auto", fontSize: 17, width: 720, autoTheme: "dark" };
    try {
      var rcSaved = JSON.parse(localStorage.getItem("astra.reader.cfg") || "null");
      if (rcSaved && typeof rcSaved === "object") {
        if (rcSaved.theme === "auto" || rcSaved.theme === "light" || rcSaved.theme === "dark") readerCfg.theme = rcSaved.theme;
        if (isFinite(Number(rcSaved.fontSize))) readerCfg.fontSize = Math.min(26, Math.max(14, Number(rcSaved.fontSize)));
        if (isFinite(Number(rcSaved.width))) readerCfg.width = Math.min(1100, Math.max(520, Number(rcSaved.width)));
      }
    } catch (_) {}

    var readerOverlay = null;
    var readerStyleEl = null;
    function postReaderState(active) {
      try { window.chrome.webview.postMessage({ type: "readerState", active: !!active }); } catch (_) {}
    }
    function postReaderPrefs() {
      try {
        window.chrome.webview.postMessage({ type: "readerPrefs", theme: readerCfg.theme, fontSize: readerCfg.fontSize, width: readerCfg.width });
      } catch (_) {}
      try { localStorage.setItem("astra.reader.cfg", JSON.stringify({ theme: readerCfg.theme, fontSize: readerCfg.fontSize, width: readerCfg.width })); } catch (_) {}
    }
    function readerResolvedTheme() {
      if (readerCfg.theme === "light" || readerCfg.theme === "dark") return readerCfg.theme;
      return readerCfg.autoTheme === "light" ? "light" : "dark";
    }
    var READER_PALETTES = {
      dark: { bg: "#12110f", fg: "#d8d2c7", title: "#f3f0e9", muted: "#938c80", border: "#39352e", block: "#c0baae", codeBg: "#1b1916", codeFg: "#c4beb3", accent: "#c7a76b", btnBg: "#1f1d19", bar: "rgba(18,17,15,.94)" },
      light: { bg: "#fbf8f1", fg: "#2d2a25", title: "#14120f", muted: "#7a7469", border: "#d9d2c4", block: "#4b463d", codeBg: "#f0ebe1", codeFg: "#3a362f", accent: "#8a6a2f", btnBg: "#fffdf8", bar: "rgba(251,248,241,.95)" }
    };
    function readerCss() {
      var p = READER_PALETTES[readerResolvedTheme()];
      var fs = readerCfg.fontSize;
      var w = readerCfg.width;
      return ":host{all:initial}" +
        ".ar-overlay{position:fixed;inset:0;z-index:2147483645;overflow-y:auto;background:" + p.bg + ";color:" + p.fg + ";text-align:left;" +
        "font:" + fs + "px/1.72 Georgia,'Times New Roman',serif;-webkit-font-smoothing:antialiased;overscroll-behavior:contain;box-sizing:border-box}" +
        ".ar-bar{position:sticky;top:0;z-index:2;display:flex;align-items:center;gap:6px;justify-content:space-between;padding:10px 18px;" +
        "background:" + p.bar + ";border-bottom:1px solid " + p.border + ";backdrop-filter:blur(8px);" +
        "font:12px 'Segoe UI',system-ui,sans-serif;color:" + p.muted + ";letter-spacing:.04em}" +
        ".ar-brand{text-transform:uppercase;white-space:nowrap}" +
        ".ar-actions{display:flex;align-items:center;gap:4px;flex-wrap:wrap;justify-content:flex-end}" +
        ".ar-btn{background:" + p.btnBg + ";border:1px solid " + p.border + ";color:" + p.title + ";border-radius:8px;padding:5px 9px;" +
        "font:12px 'Segoe UI',system-ui,sans-serif;cursor:pointer;line-height:1.2}" +
        ".ar-btn:hover{border-color:" + p.accent + "}" +
        ".ar-btn:focus-visible{outline:2px solid " + p.accent + ";outline-offset:1px}" +
        ".ar-box{max-width:" + w + "px;margin:0 auto;padding:44px 32px 96px;outline:none}" +
        ".ar-title{margin:0 0 14px;font:400 " + Math.round(fs * 2) + "px/1.2 'Segoe UI Variable Display','Segoe UI',sans-serif;color:" + p.title + ";letter-spacing:-.015em}" +
        ".ar-meta{margin:0 0 26px;color:" + p.muted + ";font:12px 'Segoe UI',sans-serif}" +
        ".ar-h{margin:30px 0 10px;font:600 " + Math.round(fs * 1.3) + "px/1.3 'Segoe UI',sans-serif;color:" + p.title + "}" +
        ".ar-p{margin:0 0 15px;color:" + p.fg + "}" +
        ".ar-quote{margin:16px 0;padding:2px 0 2px 16px;border-left:2px solid " + p.border + ";color:" + p.block + "}" +
        ".ar-pre{font:13px/1.55 Consolas,monospace;color:" + p.codeFg + ";background:" + p.codeBg + ";border:1px solid " + p.border + ";border-radius:8px;padding:12px 14px;overflow-x:auto;white-space:pre-wrap}" +
        "@media (max-width:720px){.ar-box{padding:26px 18px 72px}.ar-brand{display:none}}";
    }
    function applyReaderStyle() {
      if (!readerOverlay) return;
      if (readerStyleEl) readerStyleEl.textContent = readerCss();
      var tBtn = readerOverlay.__arThemeBtn;
      var fsLabel = readerOverlay.__arFontLabel;
      if (tBtn) tBtn.textContent = "Тема: " + (readerCfg.theme === "auto" ? "авто" : readerCfg.theme === "light" ? "светлая" : "тёмная");
      if (fsLabel) fsLabel.textContent = Math.round(readerCfg.fontSize) + "px";
    }
    function setReaderCfg(patch, persist) {
      if (patch) {
        if (patch.theme === "auto" || patch.theme === "light" || patch.theme === "dark") readerCfg.theme = patch.theme;
        var fs = Number(patch.fontSize);
        if (isFinite(fs)) readerCfg.fontSize = Math.min(26, Math.max(14, fs));
        var w = Number(patch.width);
        if (isFinite(w)) readerCfg.width = Math.min(1100, Math.max(520, Math.round(w)));
      }
      applyReaderStyle();
      if (persist) postReaderPrefs();
    }
    window.__astraReaderConfig = function (cfg) {
      if (!cfg || typeof cfg !== "object") return { theme: readerCfg.theme, fontSize: readerCfg.fontSize, width: readerCfg.width };
      if (cfg.autoTheme === "light" || cfg.autoTheme === "dark") readerCfg.autoTheme = cfg.autoTheme;
      setReaderCfg(cfg, false);
      return { theme: readerCfg.theme, fontSize: readerCfg.fontSize, width: readerCfg.width };
    };
    function closeReader() {
      var old = document.getElementById("astra-reader");
      if (old && old.parentNode) old.parentNode.removeChild(old);
      readerOverlay = null;
      readerStyleEl = null;
      postReaderState(false);
    }
    window.__astraCloseReader = closeReader;
    window.__astraToggleReader = function () {
      if (document.getElementById("astra-reader")) { closeReader(); return false; }
      var root = document.querySelector("article") || document.querySelector("main") || document.body;
      if (!root) return false;
      var overlay = document.createElement("div");
      overlay.id = "astra-reader";
      overlay.tabIndex = -1;
      overlay.setAttribute("role", "dialog");
      overlay.setAttribute("aria-label", "Режим чтения ASTRA");
      var shadow = overlay.attachShadow ? overlay.attachShadow({ mode: "open" }) : overlay;
      var styleEl = document.createElement("style");
      shadow.appendChild(styleEl);
      var wrap = document.createElement("div");
      wrap.className = "ar-overlay";
      var bar = document.createElement("div");
      bar.className = "ar-bar";
      var brand = document.createElement("span");
      brand.className = "ar-brand";
      brand.textContent = "ASTRA · Чтение";
      var actions = document.createElement("div");
      actions.className = "ar-actions";
      function mkBtn(label, title, onClick) {
        var b = document.createElement("button");
        b.type = "button";
        b.className = "ar-btn";
        b.textContent = label;
        if (title) b.title = title;
        b.addEventListener("click", function (ev) { ev.stopPropagation(); onClick(ev); });
        actions.appendChild(b);
        return b;
      }
      var themeBtn = mkBtn("Тема", "Переключить тему чтения (авто / светлая / тёмная)", function () {
        var order = ["auto", "light", "dark"];
        var next = order[(order.indexOf(readerCfg.theme) + 1) % order.length];
        setReaderCfg({ theme: next }, true);
      });
      mkBtn("A−", "Меньше шрифт", function () { setReaderCfg({ fontSize: readerCfg.fontSize - 1 }, true); });
      var fsLabel = document.createElement("span");
      fsLabel.textContent = Math.round(readerCfg.fontSize) + "px";
      fsLabel.style.cssText = "min-width:34px;text-align:center;font:12px 'Segoe UI',sans-serif;";
      actions.appendChild(fsLabel);
      mkBtn("A+", "Больше шрифт", function () { setReaderCfg({ fontSize: readerCfg.fontSize + 1 }, true); });
      mkBtn("⇥", "Уже колонка", function () { setReaderCfg({ width: readerCfg.width - 80 }, true); });
      mkBtn("⇤", "Шире колонка", function () { setReaderCfg({ width: readerCfg.width + 80 }, true); });
      mkBtn("Закрыть (Esc)", "Выйти из режима чтения", function () { closeReader(); });
      bar.appendChild(brand);
      bar.appendChild(actions);
      wrap.appendChild(bar);
      var box = document.createElement("div");
      box.className = "ar-box";
      box.tabIndex = -1;
      var h1 = root.querySelector("h1");
      var title = document.createElement("h1");
      title.className = "ar-title";
      title.textContent = (h1 && h1.innerText.trim()) || document.title || "";
      box.appendChild(title);
      var meta = document.createElement("div");
      meta.className = "ar-meta";
      try { meta.textContent = (location.hostname || "") + " · режим чтения"; } catch (_) {}
      box.appendChild(meta);
      var nodes = root.querySelectorAll("h2,h3,p,li,blockquote,pre");
      var added = 0;
      for (var i = 0; i < nodes.length && added < 900; i++) {
        var src = nodes[i];
        if (overlay.contains(src)) continue;
        if (src.closest && src.closest("nav,aside,footer,header,form,figure,[role=navigation],[aria-hidden=true]")) continue;
        var t = (src.innerText || "").replace(/\s+/g, " ").trim();
        if (t.length < 2) continue;
        var tag = src.tagName.toLowerCase();
        var el = document.createElement(tag === "h2" || tag === "h3" ? tag : tag === "blockquote" ? "blockquote" : tag === "pre" ? "pre" : "p");
        if (tag === "pre") { el.className = "ar-pre"; el.textContent = src.innerText; }
        else if (tag === "h2" || tag === "h3") { el.className = "ar-h"; el.textContent = t; }
        else if (tag === "blockquote") { el.className = "ar-quote"; el.textContent = t; }
        else { el.className = "ar-p"; el.textContent = t; }
        box.appendChild(el);
        added++;
      }
      wrap.appendChild(box);
      shadow.appendChild(wrap);
      readerOverlay = overlay;
      readerStyleEl = styleEl;
      overlay.__arThemeBtn = themeBtn;
      overlay.__arFontLabel = fsLabel;
      applyReaderStyle();
      (document.body || document.documentElement).appendChild(overlay);
      try { box.focus(); } catch (_) {}
      postReaderState(true);
      return true;
    };
    // Esc внутри режима чтения закрывает только оверлей.
    document.addEventListener("keydown", function (e) {
      if (e.key !== "Escape" || !document.getElementById("astra-reader")) return;
      e.preventDefault();
      e.stopPropagation();
      closeReader();
    }, true);
  } catch (_) {}

  /* ── 7. Определение языка страницы ── */
  try {
    window.__astraDetectLang = function () {
      var htmlLang = (document.documentElement.getAttribute("lang") || "").toLowerCase();
      var text = "";
      try { text = ((document.body && document.body.innerText) || "").slice(0, 5000); } catch (_) {}
      var cyr = (text.match(/[а-яёіїєґ]/gi) || []).length;
      var lat = (text.match(/[a-z]/gi) || []).length;
      var lang = "";
      var m = htmlLang.match(/^([a-z]{2,3})/);
      if (m) lang = m[1];
      if (cyr > lat * 1.2) {
        if (!lang || lang === "en" || lang === "ru") {
          lang = /[іїєґ]/i.test(text) ? "uk" : (/ў/i.test(text) ? "be" : "ru");
        }
      } else if (lat > cyr * 1.2) {
        if (!lang || lang === "ru" || lang === "uk" || lang === "be") lang = "en";
      }
      if (lang === "ru" || lang === "uk" || lang === "be" || lang === "en" || lang === "de" || lang === "es") {
        // ok
      } else if (lang) {
        lang = "en";
      } else {
        lang = "en";
      }
      var reader = false;
      try { reader = !!(window.__astraReaderAvailable && window.__astraReaderAvailable()); } catch (_) {}
      return { lang: lang, reader: reader };
    };
  } catch (_) {}

  /* ── 8. Перевод страницы (быстрый: одна заявка, потоковые пачки, кэш в хосте) ── */
  try {
    if (!window.__astraTrans) {
      var pending = Object.create(null);
      var reqSeq = 0;
      var transGen = 0;
      window.__astraTrans = { active: false, lang: "", nodes: [], gen: 0 };

      window.__astraTranslateChunk = function (id, items) {
        var p = pending[id];
        if (!p || p.gen !== transGen || !items || !items.length) return;
        for (var i = 0; i < items.length; i++) {
          var pair = items[i];
          if (!pair || pair.length < 2) continue;
          var it = p.items[pair[0]];
          var tr = pair[1];
          if (!it || typeof tr !== "string" || !tr.length) continue;
          it.translated = tr;
          try { if (it.node.isConnected) it.node.nodeValue = tr; } catch (_) {}
        }
      };

      window.__astraTranslateDone = function (id, ok, error) {
        var p = pending[id];
        if (!p) return;
        delete pending[id];
        if (p.timer) clearTimeout(p.timer);
        if (ok) p.resolve(true);
        else p.reject(new Error(error || "translate failed"));
      };

      window.__astraTranslateResult = function (id, res) {
        var p = pending[id];
        if (!p) return;
        if (res && res.ok) {
          window.__astraTranslateChunk(id, (res.texts || []).map(function (t, i) { return [i, t]; }));
          window.__astraTranslateDone(id, true, "");
        } else {
          window.__astraTranslateDone(id, false, (res && res.error) || "translate failed");
        }
      };

      function requestTranslate(texts, lang, gen, items) {
        return new Promise(function (resolve, reject) {
          var id = ++reqSeq;
          var timer = setTimeout(function () {
            if (pending[id]) { delete pending[id]; reject(new Error("timeout")); }
          }, 60000);
          pending[id] = { resolve: resolve, reject: reject, gen: gen, items: items, timer: timer };
          try {
            window.chrome.webview.postMessage({ type: "translateRequest", id: id, lang: lang, texts: texts });
          } catch (e) {
            delete pending[id]; clearTimeout(timer); reject(e);
          }
        });
      }

      function skipParent(el) {
        if (!el) return true;
        var tag = (el.tagName || "").toUpperCase();
        if (["SCRIPT", "STYLE", "NOSCRIPT", "TEXTAREA", "CODE", "PRE", "SVG", "SELECT", "OPTION", "CANVAS", "IFRAME", "TITLE"].indexOf(tag) >= 0) return true;
        if (el.isContentEditable) return true;
        try {
          if (el.closest && el.closest('[translate="no"], .notranslate, #astra-reader, #astra-toast')) return true;
        } catch (_) {}
        return false;
      }

      function collectTextNodes() {
        var out = [];
        if (!document.body) return out;
        var walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT, {
          acceptNode: function (node) {
            var v = node.nodeValue;
            if (!v || !v.trim()) return NodeFilter.FILTER_REJECT;
            if (!/[A-Za-z\u00C0-\u024F\u0400-\u04FF\u3040-\u30FF\u4E00-\u9FFF]/.test(v)) return NodeFilter.FILTER_REJECT;
            if (skipParent(node.parentElement)) return NodeFilter.FILTER_REJECT;
            return NodeFilter.FILTER_ACCEPT;
          }
        });
        var n;
        while ((n = walker.nextNode()) && out.length < 2400) {
          if ((n.nodeValue || "").trim().length >= 2) out.push(n);
        }
        return out;
      }

      // Сначала переводим видимые на экране блоки, затем остальную страницу.
      function prioritizeVisible(nodes) {
        var vis = [], rest = [];
        var vw = window.innerWidth || 0, vh = window.innerHeight || 0;
        var cache = typeof Map !== "undefined" ? new Map() : null;
        for (var i = 0; i < nodes.length; i++) {
          var el = nodes[i].parentElement;
          var r = null;
          if (el) {
            if (cache) {
              r = cache.get(el);
              if (r === undefined) { try { r = el.getBoundingClientRect(); } catch (_) { r = null; } cache.set(el, r); }
            } else {
              try { r = el.getBoundingClientRect(); } catch (_) { r = null; }
            }
          }
          if (r && r.width > 0 && r.height > 0 && r.bottom > 0 && r.top < vh && r.right > 0 && r.left < vw) vis.push(nodes[i]);
          else rest.push(nodes[i]);
        }
        return vis.concat(rest);
      }

      window.__astraShowOriginal = function () {
        transGen++;
        for (var id in pending) {
          try { clearTimeout(pending[id].timer); pending[id].reject(new Error("cancelled")); } catch (_) {}
        }
        pending = Object.create(null);
        var st = window.__astraTrans;
        if (st && st.nodes && st.nodes.length) {
          for (var i = 0; i < st.nodes.length; i++) {
            try { if (st.nodes[i].node.isConnected) st.nodes[i].node.nodeValue = st.nodes[i].original; } catch (_) {}
          }
        }
        window.__astraTrans = { active: false, lang: "", nodes: [], gen: transGen };
        try { window.chrome.webview.postMessage({ type: "translateState", active: false, lang: "" }); } catch (_) {}
        return true;
      };

      window.__astraTranslate = async function (lang) {
        lang = String(lang || "ru");
        try { if (window.__astraTrans && window.__astraTrans.active) window.__astraShowOriginal(); } catch (_) {}
        // Новый запуск отменяет незавершённые прошлые запросы этой страницы.
        for (var pid in pending) {
          try { clearTimeout(pending[pid].timer); pending[pid].reject(new Error("cancelled")); } catch (_) {}
        }
        pending = Object.create(null);
        var gen = ++transGen;
        var nodes = prioritizeVisible(collectTextNodes());
        if (!nodes.length) {
          try { window.chrome.webview.postMessage({ type: "translateState", active: false, lang: "", error: "Нет текста для перевода" }); } catch (_) {}
          return false;
        }
        var items = nodes.map(function (n) { return { node: n, original: n.nodeValue, translated: n.nodeValue }; });
        var texts = items.map(function (it) { return it.original; });
        try {
          await requestTranslate(texts, lang, gen, items);
          if (gen !== transGen) return false;
          window.__astraTrans = { active: true, lang: lang, nodes: items, gen: gen };
          try { window.chrome.webview.postMessage({ type: "translateState", active: true, lang: lang }); } catch (_) {}
          return true;
        } catch (e) {
          if (gen !== transGen) return false;
          for (var j = 0; j < items.length; j++) {
            try { if (items[j].node.isConnected) items[j].node.nodeValue = items[j].original; } catch (_) {}
          }
          window.__astraTrans = { active: false, lang: "", nodes: [], gen: gen };
          try { window.chrome.webview.postMessage({ type: "translateState", active: false, lang: "", error: String((e && e.message) || "ошибка") }); } catch (_) {}
          return false;
        }
      };

      document.addEventListener("keydown", function (e) {
        if (e.key === "Escape") {
          var r = document.getElementById("astra-reader");
          if (r && r.parentNode) { r.parentNode.removeChild(r); postReaderState(false); }
        }
      }, true);
    }
  } catch (_) {}

  /* ── 9. Мини-плеер (Picture-in-Picture) ── */
  try {
    if (!window.__astraPipHooks) {
      window.__astraPipHooks = true;
      document.addEventListener("enterpictureinpicture", function () {
        try { window.chrome.webview.postMessage({ type: "pipState", active: true }); } catch (_) {}
      }, true);
      document.addEventListener("leavepictureinpicture", function () {
        try { window.chrome.webview.postMessage({ type: "pipState", active: false }); } catch (_) {}
      }, true);
    }
    if (!window.__astraPip) {
      var astraPipBest = function () {
        var list = document.querySelectorAll("video");
        var best = null, bestScore = -1;
        for (var i = 0; i < list.length; i++) {
          var v = list[i];
          try {
            var r = v.getBoundingClientRect();
            if (r.width < 2 || r.height < 2) continue;
            var st = getComputedStyle(v);
            if (st && (st.visibility === "hidden" || st.display === "none" || parseFloat(st.opacity) === 0)) continue;
            if (!(v.readyState >= 2 || v.srcObject || v.videoWidth > 0)) continue;
            var score = r.width * r.height;
            if (!v.paused && !v.ended) score *= 4;
            if (v.disablePictureInPicture) score *= 0.01;
            if (score > bestScore) { bestScore = score; best = v; }
          } catch (_) {}
        }
        return best;
      };
      window.__astraPip = async function () {
        try {
          if (document.pictureInPictureElement) {
            await document.exitPictureInPicture();
            return { ok: true, action: "exit" };
          }
          if (document.pictureInPictureEnabled === false) return { ok: false, error: "unsupported" };
          var v = astraPipBest();
          if (!v) return { ok: false, error: "no-video" };
          if (v.disablePictureInPicture) return { ok: false, error: "disabled" };
          await v.requestPictureInPicture();
          return { ok: true, action: "enter" };
        } catch (e) {
          return { ok: false, error: "failed", detail: String((e && e.name) || e) };
        }
      };
      window.__astraPipWithToast = function () {
        if (!window.__astraPip) return Promise.resolve({ ok: false, error: "no-script" });
        return window.__astraPip().then(function (r) {
          var msg = "";
          if (r && r.ok) msg = r.action === "exit" ? "Мини-плеер закрыт" : "Видео открыто в мини-плеере · Ctrl+Shift+P — вернуть";
          else msg = (r && r.error === "no-video") ? "На странице нет видео для мини-плеера" : "Не удалось открыть мини-плеер";
          try { if (window.__astraToast) window.__astraToast(msg); } catch (_) {}
          return r;
        });
      };
    }
  } catch (_) {}

  /* ── 10. Скорость видео: playbackRate с запоминанием по сайту ── */
  try {
    if (!window.__astraSpeedState) window.__astraSpeedState = { rate: 1 };
    if (!window.__astraSpeedApi) {
      window.__astraSpeedApi = true;
      var astraIsAdVideo = function (v) {
        try {
          if (v && v.closest) {
            var p = v.closest(".html5-video-player");
            if (p && (p.classList.contains("ad-showing") || p.classList.contains("ad-interrupting"))) return true;
          }
        } catch (_) {}
        return false;
      };
      var astraApplySpeedTo = function (v, rate) {
        if (!v || v.tagName !== "VIDEO") return;
        if (astraIsAdVideo(v)) return;
        var cur = 1;
        try { cur = v.playbackRate || 1; } catch (_) { return; }
        if (Math.abs(cur - rate) <= 0.001) return;
        try {
          v.__astraSpeedSetting = true;
          v.playbackRate = rate;
        } catch (_) {}
        setTimeout(function () { try { v.__astraSpeedSetting = false; } catch (_) {} }, 80);
      };
      window.__astraApplySpeed = function (rate) {
        rate = Number(rate);
        if (!isFinite(rate) || rate <= 0) rate = 1;
        rate = Math.max(0.25, Math.min(4, rate));
        window.__astraSpeedState.rate = rate;
        var list = document.querySelectorAll("video");
        for (var i = 0; i < list.length; i++) astraApplySpeedTo(list[i], rate);
        return rate;
      };
      window.__astraSetSpeed = function (rate) {
        var r = window.__astraApplySpeed(rate);
        if (Math.abs(r - 1) > 0.001) window.__astraSpeedTouched = true;
        // Сторож нужен только когда выбрана необычная скорость: при обычной 1×
        // не создаём таймер и слушатели вовсе (не тратим ресурсы в простое).
        if (Math.abs(r - 1) > 0.001 && !window.__astraSpeedGuard) {
          window.__astraSpeedGuard = true;
          // Сторож: сайты и плееры иногда сбрасывают playbackRate при загрузке нового ролика.
          setInterval(function () {
            if (document.hidden) return;
            var target = window.__astraSpeedState.rate || 1;
            if (Math.abs(target - 1) < 0.001 && !window.__astraSpeedTouched) return;
            var list = document.querySelectorAll("video");
            for (var i = 0; i < list.length; i++) astraApplySpeedTo(list[i], target);
          }, 1200);
          document.addEventListener("play", function (e) {
            var v = e.target;
            if (v && v.tagName === "VIDEO") astraApplySpeedTo(v, window.__astraSpeedState.rate || 1);
          }, true);
          document.addEventListener("loadedmetadata", function (e) {
            var v = e.target;
            if (v && v.tagName === "VIDEO") astraApplySpeedTo(v, window.__astraSpeedState.rate || 1);
          }, true);
          document.addEventListener("ratechange", function (e) {
            var v = e.target;
            if (!v || v.tagName !== "VIDEO" || v.__astraSpeedSetting) return;
            var target = window.__astraSpeedState.rate || 1;
            // Скорость 1× по умолчанию = не вмешиваемся в собственные настройки скорости сайта/плеера.
            if (Math.abs(target - 1) < 0.001 && !window.__astraSpeedTouched) return;
            if (Math.abs((v.playbackRate || 1) - target) > 0.001 && !astraIsAdVideo(v)) {
              setTimeout(function () { astraApplySpeedTo(v, window.__astraSpeedState.rate || 1); }, 40);
            }
          }, true);
        }
        return { rate: r, videos: document.querySelectorAll("video").length };
      };
      window.__astraGetSpeed = function () {
        return { rate: window.__astraSpeedState.rate || 1, videos: document.querySelectorAll("video").length };
      };
    }
  } catch (_) {}

  /* ── 11. Предпросмотр ссылок (статусная строка внизу слева) ── */
  try {
    if (!window.__astraLinkPreviewHook) {
      window.__astraLinkPreviewHook = true;
      var lpTimer = 0, lpShown = "";
      var lpPost = function (url) {
        try { window.chrome.webview.postMessage({ type: "linkPreview", url: url || "" }); } catch (_) {}
      };
      var lpClear = function () {
        clearTimeout(lpTimer);
        if (lpShown) { lpShown = ""; lpPost(""); }
      };
      var lpFind = function (a) {
        if (!a || !a.getAttribute) return "";
        var href = a.getAttribute("href");
        if (href === null) return "";
        var h = "";
        try { h = (a.href || "").trim(); } catch (_) { return ""; }
        if (!h || !/^https?:\/\//i.test(h)) return "";
        try {
          if (h.split("#")[0] === location.href.split("#")[0] && h.indexOf("#") >= 0) return "";
        } catch (_) {}
        return h;
      };
      var lpSchedule = function (a) {
        var h = lpFind(a);
        if (!h) { lpClear(); return; }
        if (h === lpShown) return;
        clearTimeout(lpTimer);
        lpTimer = setTimeout(function () {
          if (lpFind(a) === h) { lpShown = h; lpPost(h); }
        }, 260);
      };
      document.addEventListener("mouseover", function (e) {
        var t = e.target;
        var a = t && t.closest ? t.closest("a[href]") : null;
        if (a) lpSchedule(a); else lpClear();
      }, true);
      document.addEventListener("mouseout", function (e) {
        var t = e.target;
        var a = t && t.closest ? t.closest("a[href]") : null;
        if (!a) return;
        var to = e.relatedTarget;
        if (to && a.contains && a.contains(to)) return;
        lpClear();
      }, true);
      window.addEventListener("scroll", lpClear, true);
      window.addEventListener("blur", lpClear, true);
      window.addEventListener("pagehide", lpClear, true);
    }
  } catch (_) {}

  /* ── 12. Жесты мышью: удерживать правую кнопку и вести курсор ── */
  try {
    if (!window.__astraGestureApi) {
      window.__astraGestureApi = true;
      var gCfg = { on: true, color: "#c7a76b" };
      var gDown = false, gMoved = false, gSeq = "", gPoints = [], gTrail = null, gPoly = null, gDot = null;
      var gStartX = 0, gStartY = 0, gAnchorX = 0, gAnchorY = 0, gSuppressUntil = 0;
      var gRemoveTrail = function () {
        try { if (gTrail && gTrail.parentNode) gTrail.parentNode.removeChild(gTrail); } catch (_) {}
        gTrail = null; gPoly = null; gDot = null;
      };
      var gCancel = function () {
        gDown = false; gMoved = false; gSeq = ""; gPoints = [];
        gRemoveTrail();
      };
      window.__astraSetGestures = function (on, color) {
        gCfg.on = on !== false;
        if (typeof color === "string" && /^#[0-9a-fA-F]{6}$/.test(color)) gCfg.color = color;
        if (!gCfg.on && gDown) gCancel();
      };
      var gEnsureTrail = function () {
        if (gTrail && gTrail.parentNode) return;
        try {
          var host = document.fullscreenElement || document.documentElement || document.body;
          if (!host) return;
          var ns = "http://www.w3.org/2000/svg";
          var svg = document.createElementNS(ns, "svg");
          svg.setAttribute("id", "astra-gesture-trail");
          svg.style.cssText = "position:fixed;left:0;top:0;width:100vw;height:100vh;z-index:2147483646;pointer-events:none;overflow:visible;";
          var pl = document.createElementNS(ns, "polyline");
          pl.setAttribute("fill", "none");
          pl.setAttribute("stroke", gCfg.color);
          pl.setAttribute("stroke-width", "2.4");
          pl.setAttribute("stroke-linecap", "round");
          pl.setAttribute("stroke-linejoin", "round");
          pl.setAttribute("opacity", "0.92");
          var dot = document.createElementNS(ns, "circle");
          dot.setAttribute("r", "3.2");
          dot.setAttribute("fill", gCfg.color);
          svg.appendChild(pl); svg.appendChild(dot);
          host.appendChild(svg);
          gTrail = svg; gPoly = pl; gDot = dot;
        } catch (_) {}
      };
      var gDraw = function () {
        if (!gPoly) gEnsureTrail();
        if (!gPoly) return;
        try {
          var parts = [];
          for (var i = 0; i < gPoints.length; i++) parts.push(gPoints[i][0].toFixed(1) + "," + gPoints[i][1].toFixed(1));
          gPoly.setAttribute("points", parts.join(" "));
          var last = gPoints[gPoints.length - 1];
          if (last && gDot) { gDot.setAttribute("cx", String(last[0])); gDot.setAttribute("cy", String(last[1])); }
        } catch (_) {}
      };
      var gEditableTarget = function (t) {
        try {
          var el = t && t.nodeType === 1 ? t : (t && t.parentElement);
          if (!el || !el.closest) return false;
          return !!el.closest("input,textarea,select,option,[contenteditable=''],[contenteditable='true']");
        } catch (_) { return false; }
      };
      var gInterpret = function (seq) {
        if (seq === "L") return "back";
        if (seq === "R") return "forward";
        if (seq === "DR") return "closetab";
        if (seq === "DU") return "reload";
        if (seq === "UD") return "newtab";
        if (seq === "U") return "scrolltop";
        if (seq === "D") return "scrollbottom";
        return "";
      };
      var gFinish = function () {
        if (!gDown) return;
        gDown = false;
        var moved = gMoved, seq = gSeq;
        gMoved = false; gSeq = ""; gPoints = [];
        gRemoveTrail();
        if (!moved) return;
        gSuppressUntil = performance.now() + 500;
        var act = gInterpret(seq);
        if (!act) return;
        if (act === "scrolltop") {
          try { window.scrollTo({ top: 0, behavior: "smooth" }); } catch (_) { try { window.scrollTo(0, 0); } catch (_) {} }
          return;
        }
        if (act === "scrollbottom") {
          try {
            var h = Math.max(document.documentElement ? document.documentElement.scrollHeight : 0, document.body ? document.body.scrollHeight : 0);
            window.scrollTo({ top: h, behavior: "smooth" });
          } catch (_) { try { window.scrollTo(0, 99999999); } catch (_) {} }
          return;
        }
        try { window.chrome.webview.postMessage({ type: "mouseGesture", gesture: act }); } catch (_) {}
      };
      document.addEventListener("mousedown", function (e) {
        if (window.__astraOrbitActive) return;
        if (!gCfg.on || e.button !== 2 || gEditableTarget(e.target)) return;
        gDown = true; gMoved = false; gSeq = ""; gPoints = [];
        gStartX = gAnchorX = e.clientX;
        gStartY = gAnchorY = e.clientY;
      }, true);
      document.addEventListener("mousemove", function (e) {
        if (window.__astraOrbitActive) { if (gDown) gCancel(); return; }
        if (!gDown) return;
        if (e.buttons !== undefined && (e.buttons & 2) === 0) { gFinish(); return; }
        var x = e.clientX, y = e.clientY;
        if (!gMoved) {
          var dx0 = x - gStartX, dy0 = y - gStartY;
          if (dx0 * dx0 + dy0 * dy0 < 144) return;
          gMoved = true;
          gPoints.push([gStartX, gStartY]);
        }
        var last = gPoints[gPoints.length - 1];
        if (!last || (x - last[0]) * (x - last[0]) + (y - last[1]) * (y - last[1]) >= 6) {
          gPoints.push([x, y]);
          gDraw();
        }
        var ax = x - gAnchorX, ay = y - gAnchorY;
        if (ax * ax + ay * ay >= 784) {
          var dir = Math.abs(ax) >= Math.abs(ay) ? (ax < 0 ? "L" : "R") : (ay < 0 ? "U" : "D");
          if (gSeq.slice(-1) !== dir && gSeq.length < 4) gSeq += dir;
          gAnchorX = x; gAnchorY = y;
        }
        try { e.preventDefault(); } catch (_) {}
      }, true);
      document.addEventListener("mouseup", function (e) {
        if (window.__astraOrbitActive) { if (gDown) gCancel(); return; }
        if (e.button === 2 && gDown) gFinish();
      }, true);
      document.addEventListener("contextmenu", function (e) {
        if (window.__astraOrbitActive) { if (gDown) gCancel(); return; }
        if (gMoved || performance.now() < gSuppressUntil) {
          gSuppressUntil = 0;
          gMoved = false;
          e.preventDefault();
          try { e.stopImmediatePropagation(); } catch (_) {}
          e.stopPropagation();
        }
      }, true);
      window.addEventListener("blur", function () { if (gDown) gCancel(); }, true);
      window.addEventListener("pagehide", function () { gCancel(); }, true);
    }
  } catch (_) {}

  /* ── 13. Чтение вслух (Read Aloud) через Web Speech API ── */
  try {
    if (!window.__astraReadApi) {
      window.__astraReadApi = true;
      var ra = { active: false, paused: false, rate: 1, chunks: [], index: 0, token: 0, lang: "en", bcp: "en-US", utter: null };
      var raPost = function (extra) {
        var msg = { type: "readAloudState", active: !!ra.active, paused: !!ra.paused, rate: ra.rate, index: ra.index, total: ra.chunks.length, lang: ra.lang };
        if (extra) { for (var k in extra) { try { msg[k] = extra[k]; } catch (_) {} } }
        try { window.chrome.webview.postMessage(msg); } catch (_) {}
      };
      var raSynth = function () {
        try { return window.speechSynthesis || null; } catch (_) { return null; }
      };
      var raBcp = function (code) {
        if (code === "ru") return "ru-RU";
        if (code === "uk") return "uk-UA";
        if (code === "be") return "be-BY";
        if (code === "de") return "de-DE";
        if (code === "es") return "es-ES";
        return "en-US";
      };
      var raSplit = function (text) {
        var parts = text.split(/(?<=[.!?…;:])\s+/);
        var out = [];
        for (var i = 0; i < parts.length; i++) {
          var s = (parts[i] || "").replace(/\s+/g, " ").trim();
          if (!s) continue;
          while (s.length > 230) {
            var cut = s.lastIndexOf(". ", 210);
            if (cut < 80) cut = s.lastIndexOf(" ", 210);
            if (cut < 80) cut = 210;
            out.push(s.slice(0, cut + 1).trim());
            s = s.slice(cut + 1).trim();
          }
          if (s) out.push(s);
        }
        return out;
      };
      window.__astraReadExtract = function () {
        var out = [];
        try {
          if (!document.body) return out;
          var root = document.querySelector("article") || document.querySelector("main") || document.body;
          var nodes = root.querySelectorAll("h1,h2,h3,h4,p,li,blockquote,pre,figcaption,td");
          var skipSel = "nav,aside,footer,header,form,script,style,noscript,select,textarea,button,[role=navigation],[aria-hidden=true],#astra-reader,#astra-toast,#astra-gesture-trail";
          var seen = 0;
          for (var i = 0; i < nodes.length && seen < 320 && out.length < 400; i++) {
            var el = nodes[i];
            try { if (el.closest && el.closest(skipSel)) continue; } catch (_) {}
            var tag = el.tagName ? el.tagName.toLowerCase() : "";
            if (tag === "li" && el.querySelector && el.querySelector("p,div")) continue;
            var t = (el.innerText || el.textContent || "").replace(/\s+/g, " ").trim();
            if (!t) continue;
            if (tag === "li" && t.length < 35) continue;
            if (t.length < 2) continue;
            seen++;
            var parts = raSplit(t);
            for (var j = 0; j < parts.length && out.length < 400; j++) out.push(parts[j]);
          }
          if (out.length < 2) {
            var raw = (document.body.innerText || "").replace(/\s+/g, " ").trim();
            if (raw) {
              out = [];
              var ps = raSplit(raw);
              for (var k = 0; k < ps.length && out.length < 400; k++) if (ps[k].length >= 20) out.push(ps[k].slice(0, 420));
            }
          }
        } catch (_) {}
        return out;
      };
      var raPickVoice = function (bcp) {
        var synth = raSynth();
        if (!synth || typeof synth.getVoices !== "function") return null;
        var list = [];
        try { list = synth.getVoices() || []; } catch (_) {}
        var want = String(bcp || "en-US").toLowerCase().replace("_", "-");
        var want2 = want.slice(0, 2);
        var best = null, bestScore = -1;
        for (var i = 0; i < list.length; i++) {
          var v = list[i];
          var vl = String(v.lang || "").toLowerCase().replace("_", "-");
          var score = 0;
          if (vl === want) score += 12;
          else if (vl.indexOf(want) === 0) score += 10;
          else if (vl.slice(0, 2) === want2) score += 6;
          if (score === 0) continue;
          if (v.localService) score += 2;
          if (v.default) score += 1;
          if (score > bestScore) { bestScore = score; best = v; }
        }
        return best;
      };
      var raSpeakCurrent = function () {
        var synth = raSynth();
        if (!synth || !ra.active) return;
        if (ra.index >= ra.chunks.length) {
          ra.token++; ra.active = false; ra.paused = false; ra.index = 0; ra.chunks = []; ra.utter = null;
          raPost();
          return;
        }
        try { synth.cancel(); } catch (_) {}
        var token = ra.token;
        var text = ra.chunks[ra.index];
        var u;
        try { u = new SpeechSynthesisUtterance(text); } catch (_) {
          ra.token++; ra.active = false; ra.chunks = []; raPost({ error: "unsupported" });
          return;
        }
        u.lang = ra.bcp;
        var voice = raPickVoice(ra.bcp);
        if (voice) { try { u.voice = voice; } catch (_) {} }
        u.rate = ra.rate;
        u.onend = function () {
          if (token !== ra.token || !ra.active || ra.paused) return;
          ra.index++;
          raSpeakCurrent();
        };
        u.onerror = function (ev) {
          if (token !== ra.token || !ra.active) return;
          var err = ev && ev.error ? String(ev.error) : "";
          if (err === "interrupted" || err === "canceled") return;
          if (err === "not-allowed" || err === "audio-busy" || err === "synthesis-unavailable") {
            ra.token++; ra.active = false; ra.paused = false; ra.chunks = []; ra.index = 0;
            raPost({ error: err });
            return;
          }
          ra.index++;
          if (ra.index < ra.chunks.length) raSpeakCurrent();
          else { ra.token++; ra.active = false; ra.paused = false; ra.index = 0; ra.chunks = []; raPost(); }
        };
        ra.utter = u;
        try { synth.speak(u); } catch (_) {
          ra.token++; ra.active = false; ra.chunks = []; raPost({ error: "failed" });
        }
      };
      window.__astraReadStart = function (rate) {
        var synth = raSynth();
        if (!synth || typeof SpeechSynthesisUtterance === "undefined") {
          raPost({ active: false, error: "unsupported" });
          return { ok: false, error: "unsupported" };
        }
        rate = Number(rate);
        if (!isFinite(rate) || rate <= 0) rate = 1;
        rate = Math.max(0.5, Math.min(2, rate));
        ra.token++;
        try { synth.cancel(); } catch (_) {}
        var chunks = window.__astraReadExtract();
        if (!chunks.length) {
          ra.active = false; ra.paused = false; ra.chunks = []; ra.index = 0;
          raPost({ active: false });
          return { ok: false, error: "no-text" };
        }
        var lang = "en";
        try { var d = window.__astraDetectLang ? window.__astraDetectLang() : null; if (d && d.lang) lang = d.lang; } catch (_) {}
        if (["ru", "uk", "be", "de", "es", "en"].indexOf(lang) < 0) lang = "en";
        ra.active = true; ra.paused = false; ra.rate = rate;
        ra.chunks = chunks; ra.index = 0; ra.lang = lang; ra.bcp = raBcp(lang);
        ra.token++;
        raPost();
        raSpeakCurrent();
        return { ok: true, total: chunks.length, lang: lang };
      };
      window.__astraReadPause = function () {
        if (!ra.active || ra.paused) return { ok: true, active: ra.active, paused: ra.paused };
        ra.paused = true;
        try { raSynth().pause(); } catch (_) {}
        raPost();
        return { ok: true, active: true, paused: true };
      };
      window.__astraReadResume = function () {
        if (!ra.active || !ra.paused) return { ok: true, active: ra.active, paused: ra.paused };
        ra.paused = false;
        try { raSynth().resume(); } catch (_) {}
        raPost();
        return { ok: true, active: true, paused: false };
      };
      window.__astraReadStop = function (silent) {
        var was = ra.active;
        ra.token++; ra.active = false; ra.paused = false; ra.chunks = []; ra.index = 0; ra.utter = null;
        try { var s = raSynth(); if (s) s.cancel(); } catch (_) {}
        if (!silent) raPost();
        return { ok: true, was: was };
      };
      window.__astraReadSetRate = function (rate) {
        rate = Number(rate);
        if (!isFinite(rate) || rate <= 0) rate = 1;
        rate = Math.max(0.5, Math.min(2, rate));
        ra.rate = rate;
        if (ra.active) {
          ra.paused = false;
          ra.token++;
          raSpeakCurrent();
        }
        raPost();
        return { ok: true, rate: rate };
      };
      document.addEventListener("keydown", function (e) {
        if (e.key !== "Escape" || !ra.active) return;
        e.preventDefault();
        try { e.stopImmediatePropagation(); } catch (_) {}
        e.stopPropagation();
        window.__astraReadStop();
      }, true);
      window.addEventListener("pagehide", function () {
        try {
          if (ra.active || ra.paused) {
            ra.token++; ra.active = false; ra.paused = false;
            var s = raSynth(); if (s) s.cancel();
          }
        } catch (_) {}
      }, true);
    }
  } catch (_) {}
})();
""";

    /// <summary>
    /// Выделение прямоугольной области на странице для снимка (Ctrl+Shift+4).
    /// Рисует затемнение, рамку с уголками, размер и подсказку; после отпускания кнопки
    /// отправляет хосту {type:"regionShot", token, rect, scrollX, scrollY, dpr}.
    /// </summary>
    public const string RegionScript = """
(function () {
  "use strict";
  try { if (window.top !== window) return; } catch (_) { return; }
  if (window.__astraRegionShot) return;

  window.__astraRegionShot = function (accent, token) {
    try {
      if (document.getElementById("astra-region-overlay")) return;
      var accentColor = /^#[0-9a-fA-F]{6}$/.test(String(accent || "")) ? String(accent) : "#c7a76b";
      var docEl = document.documentElement;
      if (!docEl || !document.body) return;

      var root = document.createElement("div");
      root.id = "astra-region-overlay";
      root.tabIndex = -1;
      root.setAttribute("aria-hidden", "true");
      root.style.cssText = "position:fixed;left:0;top:0;right:0;bottom:0;z-index:2147483646;cursor:crosshair;overflow:hidden;margin:0;padding:0;border:0;outline:none;background:transparent;user-select:none;-webkit-user-select:none;touch-action:none;";

      function mkLayer(bg) {
        var d = document.createElement("div");
        d.style.position = "absolute";
        d.style.left = "0px"; d.style.top = "0px";
        d.style.width = "0px"; d.style.height = "0px";
        d.style.pointerEvents = "none";
        if (bg) d.style.background = bg;
        d.style.zIndex = "1";
        root.appendChild(d);
        return d;
      }
      function place(el, x, y, w, h) {
        var st = el.style;
        st.left = x + "px"; st.top = y + "px";
        st.width = Math.max(0, w) + "px"; st.height = Math.max(0, h) + "px";
      }
      function viewport() {
        return {
          w: Math.max(1, window.innerWidth || docEl.clientWidth || 1),
          h: Math.max(1, window.innerHeight || docEl.clientHeight || 1)
        };
      }

      var scrimBg = "rgba(9,9,8,.42)";
      var scrims = [mkLayer(scrimBg), mkLayer(scrimBg), mkLayer(scrimBg), mkLayer(scrimBg)];

      var sel = document.createElement("div");
      sel.style.cssText = "position:absolute;left:0;top:0;width:0;height:0;display:none;pointer-events:none;box-sizing:border-box;border:1px solid " + accentColor + ";border-radius:1px;box-shadow:0 0 0 1px rgba(0,0,0,.45),0 10px 34px rgba(0,0,0,.30);z-index:2;";
      var corners = [];
      var cornerCss = [
        "left:-2px;top:-2px;border-left:2px solid " + accentColor + ";border-top:2px solid " + accentColor + ";border-top-left-radius:3px;",
        "right:-2px;top:-2px;border-right:2px solid " + accentColor + ";border-top:2px solid " + accentColor + ";border-top-right-radius:3px;",
        "left:-2px;bottom:-2px;border-left:2px solid " + accentColor + ";border-bottom:2px solid " + accentColor + ";border-bottom-left-radius:3px;",
        "right:-2px;bottom:-2px;border-right:2px solid " + accentColor + ";border-bottom:2px solid " + accentColor + ";border-bottom-right-radius:3px;"
      ];
      for (var ci = 0; ci < 4; ci++) {
        var cn = document.createElement("div");
        cn.style.cssText = "position:absolute;width:11px;height:11px;display:none;pointer-events:none;box-sizing:border-box;" + cornerCss[ci];
        sel.appendChild(cn);
        corners.push(cn);
      }
      root.appendChild(sel);

      var badge = document.createElement("div");
      badge.style.cssText = "position:absolute;left:0;top:0;display:none;pointer-events:none;box-sizing:border-box;background:rgba(16,16,14,.94);color:#ffffff;border:1px solid " + accentColor + ";border-radius:7px;padding:6px 9px;font:600 11px/1.1 'Segoe UI',system-ui,-apple-system,sans-serif;white-space:nowrap;letter-spacing:.02em;box-shadow:0 4px 14px rgba(0,0,0,.36);z-index:3;";
      root.appendChild(badge);

      var hintText = "Выделите область для снимка · Esc или правая кнопка — отмена";
      var hint = document.createElement("div");
      hint.textContent = hintText;
      hint.style.cssText = "position:absolute;left:50%;top:16px;transform:translateX(-50%);max-width:92vw;pointer-events:none;box-sizing:border-box;background:rgba(16,16,14,.92);color:#f4f1ea;border:1px solid rgba(255,255,255,.14);border-radius:999px;padding:8px 14px;font:500 12.5px/1.25 'Segoe UI',system-ui,-apple-system,sans-serif;text-align:center;white-space:normal;box-shadow:0 6px 22px rgba(0,0,0,.4);z-index:4;";
      root.appendChild(hint);

      var active = true, dragging = false, moved = false;
      var sx = 0, sy = 0, cx = 0, cy = 0;

      function resetVisual() {
        var vp = viewport();
        place(scrims[0], 0, 0, vp.w, vp.h);
        place(scrims[1], 0, 0, 0, 0);
        place(scrims[2], 0, 0, 0, 0);
        place(scrims[3], 0, 0, 0, 0);
        sel.style.display = "none";
        badge.style.display = "none";
      }

      function layout() {
        var vp = viewport();
        var x1 = Math.min(sx, cx), y1 = Math.min(sy, cy), x2 = Math.max(sx, cx), y2 = Math.max(sy, cy);
        var w = x2 - x1, h = y2 - y1;
        place(scrims[0], 0, 0, vp.w, y1);
        place(scrims[1], 0, y1, x1, h);
        place(scrims[2], x2, y1, Math.max(0, vp.w - x2), h);
        place(scrims[3], 0, y2, vp.w, Math.max(0, vp.h - y2));
        if (w > 0 && h > 0) {
          place(sel, x1, y1, w, h);
          sel.style.display = "block";
          var big = w >= 24 && h >= 24;
          for (var i = 0; i < corners.length; i++) corners[i].style.display = big ? "block" : "none";
          badge.textContent = Math.round(w) + " × " + Math.round(h);
          badge.style.display = "block";
          var bw = badge.offsetWidth || 86, bh = badge.offsetHeight || 26;
          var bx = Math.max(6, Math.min(vp.w - bw - 6, x1));
          var by = y1 > bh + 14 ? y1 - bh - 8 : Math.min(vp.h - bh - 6, y2 + 8);
          place(badge, bx, by, bw, bh);
        }
      }

      var listeners = [];
      function on(target, type, fn, opts) {
        target.addEventListener(type, fn, opts);
        listeners.push([target, type, fn, opts]);
      }

      function swallowNextClick() {
        var swallow = function (ev) { ev.preventDefault(); ev.stopPropagation(); };
        try {
          window.addEventListener("click", swallow, true);
          window.addEventListener("mouseup", swallow, true);
          setTimeout(function () {
            window.removeEventListener("click", swallow, true);
            window.removeEventListener("mouseup", swallow, true);
          }, 0);
        } catch (_) {}
      }

      function cleanup() {
        active = false;
        window.__astraRegionActive = false;
        for (var i = 0; i < listeners.length; i++) {
          try { listeners[i][0].removeEventListener(listeners[i][1], listeners[i][2], listeners[i][3]); } catch (_) {}
        }
        listeners.length = 0;
        try { if (root.parentNode) root.parentNode.removeChild(root); } catch (_) {}
      }

      function cancel() {
        if (!active) return;
        cleanup();
        swallowNextClick();
      }

      function finish(x, y, w, h) {
        if (!active) return;
        var payload = {
          type: "regionShot",
          token: String(token || ""),
          rect: {
            x: Math.round(x * 100) / 100, y: Math.round(y * 100) / 100,
            w: Math.round(w * 100) / 100, h: Math.round(h * 100) / 100
          },
          scrollX: window.scrollX || 0,
          scrollY: window.scrollY || 0,
          dpr: window.devicePixelRatio || 1
        };
        cleanup();
        swallowNextClick();
        var send = function () {
          try {
            if (window.chrome && window.chrome.webview && window.chrome.webview.postMessage) window.chrome.webview.postMessage(payload);
          } catch (_) {}
        };
        try { requestAnimationFrame(function () { requestAnimationFrame(send); }); } catch (_) { send(); }
      }

      function clampToVp(v, max) { return Math.max(0, Math.min(max, v)); }

      function onDown(e) {
        if (!active) return;
        if (e.button !== 0) {
          e.stopPropagation();
          if (e.button === 2) e.preventDefault();
          return;
        }
        e.preventDefault();
        e.stopPropagation();
        var vp = viewport();
        dragging = true; moved = true;
        sx = cx = clampToVp(e.clientX, vp.w);
        sy = cy = clampToVp(e.clientY, vp.h);
        hint.textContent = "Отпустите кнопку мыши, чтобы сохранить · Esc — отмена";
        layout();
      }

      function onMove(e) {
        if (!active || !dragging) return;
        e.preventDefault();
        e.stopPropagation();
        var vp = viewport();
        cx = clampToVp(e.clientX, vp.w);
        cy = clampToVp(e.clientY, vp.h);
        layout();
      }

      function onUp(e) {
        if (!active || !dragging) return;
        if (e.button !== 0 && e.pointerType === "mouse") return;
        e.preventDefault();
        e.stopPropagation();
        var vp = viewport();
        cx = clampToVp(e.clientX, vp.w);
        cy = clampToVp(e.clientY, vp.h);
        dragging = false;
        var x1 = Math.min(sx, cx), y1 = Math.min(sy, cy);
        var w = Math.abs(cx - sx), h = Math.abs(cy - sy);
        if (w < 8 || h < 8) {
          // Слишком маленькое движение — считаем это случайным кликом и продолжаем выбор.
          sx = sy = cx = cy = 0;
          moved = false;
          hint.textContent = hintText;
          resetVisual();
          return;
        }
        finish(x1, y1, w, h);
      }

      function onCancelPointer(e) {
        if (!active) return;
        if (dragging) {
          dragging = false;
          sx = sy = cx = cy = 0;
          moved = false;
          hint.textContent = hintText;
          resetVisual();
        }
      }

      function onBlock(e) {
        if (!active) return;
        e.preventDefault();
        e.stopPropagation();
      }

      function onCtx(e) {
        if (!active) return;
        e.preventDefault();
        e.stopPropagation();
        cancel();
      }

      function onKey(e) {
        if (!active) return;
        if (e.key === "Escape" || e.code === "Escape") {
          e.preventDefault();
          e.stopPropagation();
          try { e.stopImmediatePropagation(); } catch (_) {}
          cancel();
          return;
        }
        e.preventDefault();
        e.stopPropagation();
        try { e.stopImmediatePropagation(); } catch (_) {}
      }

      function onResize() { if (active && dragging) layout(); }

      var cap = { capture: true, passive: false };
      on(window, "pointerdown", onDown, cap);
      on(window, "pointermove", onMove, cap);
      on(window, "pointerup", onUp, cap);
      on(window, "pointercancel", onCancelPointer, cap);
      on(window, "mousedown", onBlock, cap);
      on(window, "mouseup", onBlock, cap);
      on(window, "click", onBlock, cap);
      on(window, "dblclick", onBlock, cap);
      on(window, "auxclick", onBlock, cap);
      on(window, "contextmenu", onCtx, cap);
      on(window, "selectstart", onBlock, cap);
      on(window, "dragstart", onBlock, cap);
      on(window, "wheel", onBlock, cap);
      on(window, "keydown", onKey, cap);
      on(window, "keyup", onBlock, cap);
      on(window, "resize", onResize, { capture: true, passive: true });

      docEl.appendChild(root);
      window.__astraRegionActive = true;
      resetVisual();
      try { root.focus({ preventScroll: true }); } catch (_) { try { root.focus(); } catch (_) {} }
    } catch (_) {
      try { window.__astraRegionActive = false; } catch (_) {}
    }
  };
})();
""";

    /// <summary>
    /// Защита страниц в духе Helium: скрытие баннеров cookie/согласий (только известные CMP-селекторы)
    /// и блокировка фоновых ping-маяков (атрибут ping у ссылок, navigator.sendBeacon).
    /// Конфигурация приходит из хоста через window.__astraPrivacyCfg / __astraSetPrivacy({cookieBanner, blockPings}).
    /// </summary>
    public const string PrivacyScript = """
(function () {
  "use strict";
  try { if (window.top !== window) return; } catch (_) { return; }
  if (window.__astraPrivacyInstalled) return;
  window.__astraPrivacyInstalled = true;

  var initial = window.__astraPrivacyCfg || {};
  var state = {
    cookieBanner: initial.cookieBanner !== false,
    blockPings: initial.blockPings === true
  };

  var COOKIE_SELECTORS = [
    "#onetrust-banner-sdk", "#onetrust-consent-sdk", ".onetrust-pc-dark-filter",
    "#CybotCookiebotDialog", "#CybotCookiebotDialogBodyUnderlay",
    ".qc-cmp2-container", "#qc-cmp2-container",
    "#didomi-host", "#didomi-notice", ".didomi-popup-container",
    "#truste-consent-track", ".truste_overlay", ".truste_box_overlay",
    ".osano-cm-window", ".cky-consent-container", ".cky-overlay", ".cky-consent-bar",
    "#BorlabsCookieBox", ".borlabs-cookie", "#cookie-law-info-bar", "#cookie-law-info-again", ".cli-modal-backdrop",
    ".cc-window.cc-banner", ".cc-window.cc-floating",
    "#cookie-notice", "#cookie-banner", "#cookie-consent", "#gdpr-banner", "#gdpr-cookie-notice",
    ".cookie-banner", ".cookie-consent-banner", ".cookie-notice", ".gdpr-banner"
  ];
  var COOKIE_QUERY = COOKIE_SELECTORS.join(",");

  var hiddenEls = [];
  var scrollUnlocked = [];
  var observer = null;
  var debounceTimer = 0;
  var pollTimers = [];

  function isVisible(el) {
    try {
      if (!el || !el.isConnected) return false;
      var r = el.getBoundingClientRect();
      if (r.width < 2 || r.height < 2) return false;
      var cs = window.getComputedStyle(el);
      return !!cs && cs.display !== "none" && cs.visibility !== "hidden" && cs.opacity !== "0";
    } catch (_) { return false; }
  }

  function hideElement(el) {
    if (!el || el.__astraCookieHidden) return false;
    var prevStyle = el.getAttribute("style");
    var prevAria = el.getAttribute("aria-hidden");
    el.__astraCookieHidden = { style: prevStyle, aria: prevAria };
    try {
      el.style.setProperty("display", "none", "important");
      el.style.setProperty("visibility", "hidden", "important");
      el.setAttribute("aria-hidden", "true");
    } catch (_) {}
    hiddenEls.push(el);
    return true;
  }

  function unlockScroll() {
    var targets = [document.documentElement, document.body];
    for (var i = 0; i < targets.length; i++) {
      var el = targets[i];
      if (!el || el.__astraScrollSaved) continue;
      try {
        var cs = window.getComputedStyle(el);
        if (!cs) continue;
        if (cs.overflowY === "hidden" || cs.overflow === "hidden") {
          el.__astraScrollSaved = {
            oy: el.style.getPropertyValue("overflow-y"),
            ox: el.style.getPropertyValue("overflow-x"),
            poy: el.style.getPropertyPriority("overflow-y"),
            pox: el.style.getPropertyPriority("overflow-x")
          };
          el.style.setProperty("overflow-y", "auto", "important");
          scrollUnlocked.push(el);
        }
      } catch (_) {}
    }
  }

  function restoreScroll() {
    for (var i = 0; i < scrollUnlocked.length; i++) {
      var el = scrollUnlocked[i];
      var saved = el && el.__astraScrollSaved;
      if (!el || !saved) continue;
      try {
        if (saved.oy) el.style.setProperty("overflow-y", saved.oy, saved.poy); else el.style.removeProperty("overflow-y");
        if (saved.ox) el.style.setProperty("overflow-x", saved.ox, saved.pox); else el.style.removeProperty("overflow-x");
      } catch (_) {}
      try { delete el.__astraScrollSaved; } catch (_) { el.__astraScrollSaved = null; }
    }
    scrollUnlocked.length = 0;
  }

  function hidePass() {
    if (!state.cookieBanner) return;
    try {
      var nodes = document.querySelectorAll(COOKIE_QUERY);
      var hidAny = false;
      for (var i = 0; i < nodes.length; i++) {
        var el = nodes[i];
        if (!el || el.__astraCookieHidden) continue;
        if (!isVisible(el)) continue;
        if (hideElement(el)) hidAny = true;
      }
      if (hidAny) unlockScroll();
    } catch (_) {}
  }

  function restoreHidden() {
    for (var i = 0; i < hiddenEls.length; i++) {
      var el = hiddenEls[i];
      var saved = el && el.__astraCookieHidden;
      if (!el) continue;
      try {
        if (saved && saved.style === null) el.removeAttribute("style");
        else if (saved) el.setAttribute("style", saved.style);
        if (saved && saved.aria === null) el.removeAttribute("aria-hidden");
        else if (saved) el.setAttribute("aria-hidden", saved.aria);
      } catch (_) {}
      try { delete el.__astraCookieHidden; } catch (_) { el.__astraCookieHidden = null; }
    }
    hiddenEls.length = 0;
    restoreScroll();
  }

  function stripPings(root) {
    if (!state.blockPings) return;
    try {
      if (root && root.nodeType === 1) {
        if (root.tagName === "A" && root.hasAttribute && root.hasAttribute("ping")) root.removeAttribute("ping");
        var links = root.querySelectorAll ? root.querySelectorAll("a[ping]") : null;
        if (links) for (var i = 0; i < links.length; i++) links[i].removeAttribute("ping");
      }
    } catch (_) {}
  }

  function stripAllPings() {
    try { stripPings(document.documentElement || document); } catch (_) {}
  }

  // navigator.sendBeacon: при включённой защите не отправляет фоновый маяк.
  var origSendBeacon = null;
  try {
    if (navigator && typeof navigator.sendBeacon === "function") origSendBeacon = navigator.sendBeacon.bind(navigator);
  } catch (_) {}
  if (origSendBeacon) {
    var guardedSendBeacon = function () {
      if (state.blockPings) return false;
      return origSendBeacon.apply(null, arguments);
    };
    try {
      Object.defineProperty(navigator, "sendBeacon", { configurable: true, writable: true, value: guardedSendBeacon });
    } catch (_) {
      try { navigator.sendBeacon = guardedSendBeacon; } catch (_) {}
    }
  }

  // Страховка для ссылок с ping, добавленных прямо перед кликом.
  try {
    window.addEventListener("click", function (e) {
      if (!state.blockPings) return;
      try {
        var t = e.target;
        var a = t && t.closest ? t.closest("a[ping]") : null;
        if (a) a.removeAttribute("ping");
      } catch (_) {}
    }, true);
  } catch (_) {}

  function pass() {
    if (state.cookieBanner) hidePass();
    if (state.blockPings) stripAllPings();
  }

  function schedule() {
    if (debounceTimer) return;
    debounceTimer = setTimeout(function () {
      debounceTimer = 0;
      pass();
    }, 70);
  }

  function startObserver() {
    if (observer || !window.MutationObserver) return;
    try {
      var root = document.documentElement || document;
      if (!root) return;
      observer = new MutationObserver(function (muts) {
        if (!state.cookieBanner && !state.blockPings) return;
        for (var i = 0; i < muts.length; i++) {
          var m = muts[i];
          if (m.addedNodes && m.addedNodes.length) { schedule(); return; }
        }
      });
      observer.observe(root, { childList: true, subtree: true });
    } catch (_) {}
  }

  function boot() {
    startObserver();
    pass();
  }

  startObserver();
  pass();
  if (document.readyState === "loading") {
    try { document.addEventListener("DOMContentLoaded", boot, { once: true }); } catch (_) {}
  }
  try { window.addEventListener("load", boot, { once: true }); } catch (_) {}
  // Догоняем отложенные CMP-баннеры, которые показываются через class/JS после загрузки.
  try {
    [250, 900, 2200].forEach(function (delay) {
      pollTimers.push(setTimeout(function () { pass(); }, delay));
    });
  } catch (_) {}

  window.__astraSetPrivacy = function (next) {
    if (!next || typeof next !== "object") return;
    var prevCookie = state.cookieBanner, prevPing = state.blockPings;
    if (typeof next.cookieBanner === "boolean") state.cookieBanner = next.cookieBanner;
    if (typeof next.blockPings === "boolean") state.blockPings = next.blockPings;
    if (prevCookie !== state.cookieBanner) {
      if (state.cookieBanner) hidePass(); else restoreHidden();
    }
    if (state.blockPings && (!prevPing || prevPing !== state.blockPings)) stripAllPings();
    if (state.blockPings) schedule();
  };
  window.__astraGetPrivacy = function () {
    return { cookieBanner: state.cookieBanner, blockPings: state.blockPings, hidden: hiddenEls.length, unlocked: scrollUnlocked.length };
  };
})();
""";

    /// <summary>
    /// Цвет интерфейса под сайт: читает meta[name="theme-color"] (с учётом media),
    /// следит за изменениями в head без опроса и отправляет цвет в хост только при смене.
    /// </summary>
    public const string ThemeColorScript = """
(function () {
  "use strict";
  try {
    if (window.top !== window) return;
    var last = "";
    function normalize(raw) {
      raw = String(raw || "").trim().toLowerCase();
      var m = /^#([0-9a-f]{3}|[0-9a-f]{6})$/.exec(raw);
      if (m) {
        var h = m[1];
        if (h.length === 3) h = h[0] + h[0] + h[1] + h[1] + h[2] + h[2];
        return "#" + h;
      }
      var r = /^rgba?\(\s*(\d{1,3})[\s,]+(\d{1,3})[\s,]+(\d{1,3})/.exec(raw);
      if (r) {
        var rr = Math.min(255, +r[1]), gg = Math.min(255, +r[2]), bb = Math.min(255, +r[3]);
        return "#" + ((1 << 24) + (rr << 16) + (gg << 8) + bb).toString(16).slice(1);
      }
      return "";
    }
    function read() {
      var metas = document.querySelectorAll ? document.querySelectorAll('meta[name="theme-color" i]') : [];
      var pick = "";
      for (var i = 0; i < metas.length; i++) {
        var el = metas[i];
        var media = (el.getAttribute("media") || "").trim();
        if (media) {
          var ok = false;
          try { ok = window.matchMedia(media).matches; } catch (_) { ok = false; }
          if (!ok) continue;
        }
        var c = normalize(el.getAttribute("content") || el.content || "");
        if (c) { pick = c; if (media) break; }
      }
      return pick;
    }
    function send() {
      var c = read();
      if (c === last) return;
      last = c;
      try { window.chrome.webview.postMessage({ type: "themeColor", color: c }); } catch (_) {}
    }
    var started = false;
    function start() {
      if (started) return;
      started = true;
      send();
      try {
        if (window.MutationObserver && document.head) {
          var mo = new MutationObserver(function () { send(); });
          mo.observe(document.head, { childList: true, subtree: true, attributes: true, attributeFilter: ["content", "media", "name"] });
        }
      } catch (_) {}
      try {
        if (window.matchMedia) {
          var mq = window.matchMedia("(prefers-color-scheme: dark)");
          if (mq && mq.addEventListener) mq.addEventListener("change", send);
          else if (mq && mq.addListener) mq.addListener(send);
        }
      } catch (_) {}
      try { window.addEventListener("pageshow", send); } catch (_) {}
    }
    if (document.readyState === "loading") {
      try { document.addEventListener("DOMContentLoaded", start, { once: true }); } catch (_) {}
    } else start();
  } catch (_) {}
})();
""";
}
