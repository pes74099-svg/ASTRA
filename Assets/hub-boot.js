/* ASTRA hub — запуск и горячие клавиши. */
(function () {
  "use strict";
  var H = window.__AstraHub;
  if (!H) return;
  function boot() {
    try { H.start(); } catch (err) {
      try { console.error("ASTRA hub boot:", err); } catch (x) {}
    }
  }
  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", boot);
  else boot();
})();
