// TurboGet floating pill: follows the largest <video> on the page and hands
// the best sniffed media of this tab to the local app with one click.
// The pill lives in a shadow root so host page styles cannot disturb it.
(() => {
  if (window.__tgPillLoaded) return;
  window.__tgPillLoaded = true;

  const MIN_W = 200;
  const MIN_H = 100;
  let host = null;
  let shadow = null;
  let btn = null;
  let label = null;
  let noticeEl = null;
  let current = null;
  let busy = false;

  function biggestVideo() {
    let best = null;
    let area = 0;
    for (const v of document.querySelectorAll("video")) {
      if (!v.getClientRects().length) continue;
      if (v.clientWidth < MIN_W || v.clientHeight < MIN_H) continue;
      const r = v.getBoundingClientRect();
      const a = r.width * r.height;
      if (a > area) {
        area = a;
        best = v;
      }
    }
    return best;
  }

  function createPill() {
    if (host) return;
    host = document.createElement("div");
    host.style.cssText = "position:fixed;left:0;top:0;width:0;height:0;z-index:2147483646;";
    shadow = host.attachShadow({ mode: "open" });
    shadow.innerHTML = `
      <style>
        .pill {
          position: fixed; transform: translateY(-50%);
          display: flex; align-items: center; gap: 6px;
          padding: 6px 11px; border: none; border-radius: 999px;
          background: rgba(15,17,21,.78); color: #f5e6c8;
          font: 12px/1 "Segoe UI", "Microsoft YaHei UI", sans-serif;
          cursor: pointer; user-select: none; opacity: .9;
          box-shadow: 0 4px 14px rgba(0,0,0,.35);
          transition: background .15s, transform .15s, opacity .15s;
        }
        .pill:hover { background: rgba(24,28,34,.94); opacity: 1; }
        .pill.busy { opacity: .55; pointer-events: none; }
        .pill svg { width: 13px; height: 13px; fill: currentColor; }
        .notice {
          position: fixed; max-width: 300px; padding: 6px 10px;
          border-radius: 8px; background: rgba(15,17,21,.88); color: #fff;
          font: 12px/1.35 "Segoe UI", "Microsoft YaHei UI", sans-serif;
          box-shadow: 0 4px 14px rgba(0,0,0,.35); pointer-events: none;
          white-space: nowrap; overflow: hidden; text-overflow: ellipsis;
        }
      </style>
      <button class="pill" title="用 TurboGet 下载这个视频">
        <svg viewBox="0 0 16 16"><path d="M7.2 1h1.6v8.1l2.8-2.8 1.1 1.1L8 12.1 3.3 7.4l1.1-1.1 2.8 2.8V1zM2 14h12v-2h1.6v2.4c0 .9-.7 1.6-1.6 1.6H2c-.9 0-1.6-.7-1.6-1.6V12H2v2z"/></svg>
        <span class="lbl">TurboGet</span>
      </button>`;
    btn = shadow.querySelector(".pill");
    label = shadow.querySelector(".lbl");
    btn.addEventListener("click", onClick, true);
    document.documentElement.appendChild(host);
  }

  function place() {
    if (!btn || !current) return;
    const r = current.getBoundingClientRect();
    if (r.bottom < 0 || r.top > window.innerHeight || r.right < 0 || r.left > window.innerWidth) {
      btn.style.display = "none";
      return;
    }
    btn.style.display = "flex";
    btn.style.top = Math.max(r.top, 0) + 26 + "px";
    btn.style.left = Math.max(r.right - 98, 8) + "px";
  }

  function destroy() {
    if (host) host.remove();
    host = null;
    shadow = null;
    btn = null;
    label = null;
    current = null;
  }

  function ensure() {
    const v = biggestVideo();
    if (!v) {
      destroy();
      return;
    }
    current = v;
    createPill();
    place();
  }

  function showNotice(text) {
    if (!shadow) return;
    if (noticeEl) noticeEl.remove();
    noticeEl = document.createElement("div");
    noticeEl.className = "notice";
    noticeEl.textContent = text;
    shadow.appendChild(noticeEl);
    const r = current ? current.getBoundingClientRect() : { top: 40, right: 320 };
    noticeEl.style.top = Math.max(r.top, 0) + 26 + "px";
    noticeEl.style.left = Math.max(r.right - 330, 8) + "px";
    setTimeout(() => {
      if (noticeEl) {
        noticeEl.remove();
        noticeEl = null;
      }
    }, 5000);
  }

  async function onClick(ev) {
    ev.preventDefault();
    ev.stopPropagation();
    if (busy) return;
    busy = true;
    btn.classList.add("busy");
    const old = label ? label.textContent : "";
    if (label) label.textContent = "提交中…";
    try {
      const r = await chrome.runtime.sendMessage({ type: "tg-panel" });
      if (r && r.ok) showNotice(`已交给 TurboGet · 任务 #${r.id}`);
      else showNotice((r && r.error) || "提交失败：请确认 TurboGet 已安装并可运行");
    } catch (e) {
      showNotice("TurboGet 未连接，请先运行 turboget serve");
    } finally {
      busy = false;
      btn.classList.remove("busy");
      if (label) label.textContent = old;
    }
  }

  // Players resize without emitting scroll events, so poll gently as well.
  setInterval(ensure, 900);
  window.addEventListener("scroll", place, true);
  window.addEventListener("resize", place);
  document.addEventListener("visibilitychange", ensure);
  ensure();
})();
