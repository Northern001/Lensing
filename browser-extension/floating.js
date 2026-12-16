// Lensing floating pill: follows the largest <video> on the page and hands
// the best sniffed media of this tab to the local app with one click.
// The pill lives in a shadow root so host page styles cannot disturb it.
(() => {
  if (window.__tgPillLoaded) return;
  window.__tgPillLoaded = true;

  // Hand the user's own login state to the desktop vault once per visit.
  // Cookies (including HttpOnly) are read by the background script; Aliyun
  // keeps an access_token in localStorage instead of a plain cookie.
  const LOGIN_SERVICES = [
    ["alipan.com", "aliyun"],
    ["aliyundrive.com", "aliyun"],
    ["pan.quark.cn", "quark"],
    ["drive.quark.cn", "quark"],
    ["drive.uc.cn", "uc"],
    ["fast.uc.cn", "uc"],
    ["123pan.com", "123pan"],
    ["123684.com", "123pan"],
    ["123865.com", "123pan"],
    ["123912.com", "123pan"],
    ["115.com", "115"],
    ["pan.baidu.com", "baidu"],
    ["pan.xunlei.com", "xunlei"],
    ["yun.139.com", "139"],
    ["cloud.189.cn", "tianyi"],
  ];

  function syncLogin() {
    const host = location.hostname.toLowerCase();
    const entry = LOGIN_SERVICES.find(
      ([suffix]) => host === suffix || host.endsWith("." + suffix)
    );
    if (!entry) return;
    const service = entry[1];
    let token = "";
    if (service === "aliyun") {
      try {
        const raw = localStorage.getItem("token");
        if (raw) {
          const parsed = JSON.parse(raw);
          // 整段 localStorage.token（access_token + refresh_token + default_drive_id）原样交给桌面端：
          // 只传裸 access_token 会让解析器缺 default_drive_id、无法续期。
          if (parsed && (parsed.access_token || (parsed.token && parsed.token.access_token)))
            token = raw;
        }
      } catch (e) {
        token = "";
      }
      // 未登录时不发同步，避免后台退回 Cookie 把已保存的 token 覆盖。
      if (!token) return;
    } else if (service === "xunlei") {
      try {
        for (let i = 0; i < localStorage.length; i++) {
          const k = localStorage.key(i);
          if (!k || !k.startsWith("credentials_")) continue;
          const v = JSON.parse(localStorage.getItem(k) || "{}");
          if (v && v.access_token) {
            token = JSON.stringify({
              authorization: (v.token_type || "Bearer") + " " + v.access_token,
              refresh_token: v.refresh_token || "",
            });
            break;
          }
        }
      } catch (e) {
        token = "";
      }
    }
    const key = "tg-login-" + service;
    // 每 10 分钟（或令牌变化时）重新同步一次，登录态续期后能尽快写回登录库。
    const marker = (token || "cookie") + ":" + Math.floor(Date.now() / 600000);
    try {
      if (sessionStorage.getItem(key) === marker) return;
      sessionStorage.setItem(key, marker);
      const pending = chrome.runtime.sendMessage({
        type: "tg-login-sync",
        service,
        url: location.href,
        token,
      });
      if (pending && pending.catch) pending.catch(() => {});
    } catch (e) {
      // Extension was reloaded and this old content script is orphaned.
    }
  }

  setTimeout(syncLogin, 1800);
  setTimeout(syncLogin, 7000);
  setInterval(syncLogin, 30000);
  document.addEventListener("visibilitychange", () => {
    if (!document.hidden) syncLogin();
  });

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
      <button class="pill" title="用 Lensing 下载这个视频">
        <svg viewBox="0 0 16 16"><path d="M7.2 1h1.6v8.1l2.8-2.8 1.1 1.1L8 12.1 3.3 7.4l1.1-1.1 2.8 2.8V1zM2 14h12v-2h1.6v2.4c0 .9-.7 1.6-1.6 1.6H2c-.9 0-1.6-.7-1.6-1.6V12H2v2z"/></svg>
        <span class="lbl">Lensing</span>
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
      if (r && r.ok) showNotice(`已交给 Lensing · 任务 #${r.id}`);
      else showNotice((r && r.error) || "提交失败：请确认 Lensing 已安装并可运行");
    } catch (e) {
      const alive = !!(chrome && chrome.runtime && chrome.runtime.id);
      showNotice(alive
        ? "扩展未响应：到 edge://extensions 重新加载 Lensing，并确认桌面程序已启动"
        : "扩展刚更新过：刷新本页后再点 Lensing");
    } finally {
      busy = false;
      if (btn) btn.classList.remove("busy");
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
