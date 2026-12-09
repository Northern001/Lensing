// TurboGet browser bridge: hands URLs to the local TurboGet serve API.
// Works in Edge and Chrome (Manifest V3).

const DEFAULTS = { port: 8765, threads: 8, chunkKiB: 1024, takeover: false };

async function getSettings() {
  const stored = await chrome.storage.sync.get(DEFAULTS);
  return { ...DEFAULTS, ...stored };
}

async function apiBase() {
  const s = await getSettings();
  return `http://127.0.0.1:${s.port}`;
}

async function serverOnline(timeoutMs = 1500) {
  try {
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), timeoutMs);
    const res = await fetch(`${await apiBase()}/api/ping`, {
      signal: controller.signal,
      cache: "no-store",
    });
    clearTimeout(timer);
    return res.ok;
  } catch (e) {
    return false;
  }
}

// ---- Task visibility: toolbar badge + duplicate takeover guard -----------
const BADGE_ALARM = "tg-badge";

async function listActiveTasks() {
  try {
    const res = await fetch(`${await apiBase()}/api/tasks`, { cache: "no-store" });
    if (!res.ok) return [];
    const data = await res.json();
    return (data.tasks || []).filter((t) => t.state === "running" || t.state === "queued");
  } catch (e) {
    return [];
  }
}

async function updateBadge() {
  const active = await listActiveTasks();
  try {
    await chrome.action.setBadgeBackgroundColor({ color: "#0067C0" });
    await chrome.action.setBadgeText({ text: active.length ? String(active.length) : "" });
    if (active.length) await chrome.alarms.create(BADGE_ALARM, { periodInMinutes: 0.5 });
    else await chrome.alarms.clear(BADGE_ALARM);
  } catch (e) {
    // badge is best-effort
  }
  return active.length;
}

async function findActiveTask(url) {
  const active = await listActiveTasks();
  return active.find((t) => t.url === url) || null;
}

chrome.alarms.onAlarm.addListener((alarm) => {
  if (alarm.name === BADGE_ALARM) updateBadge();
});

chrome.runtime.onStartup.addListener(() => updateBadge());
updateBadge();

function notify(title, message) {
  try {
    chrome.notifications.create("", {
      type: "basic",
      iconUrl: "icons/icon128.png",
      title,
      message: String(message || "").slice(0, 180),
    });
  } catch (e) {
    // notifications are best-effort
  }
}

async function sendDownload(url, options = {}) {
  const s = await getSettings();
  const params = new URLSearchParams();
  params.set("url", url);
  params.set("threads", String(options.threads ?? s.threads));
  params.set("chunk", String(options.chunkKiB ?? s.chunkKiB));
  if (options.referer) params.append("header", "Referer: " + options.referer);
  if (options.force) params.set("force", "1");
  const res = await fetch(`${await apiBase()}/api/download?${params.toString()}`);
  if (!res.ok) throw new Error(`HTTP ${res.status}`);
  const data = await res.json();
  if (!data.ok) throw new Error(data.error || "API error");
  updateBadge();
  notify("已交给 TurboGet", `任务 #${data.id} · 进度见工具栏图标角标`);
  return data;
}

chrome.runtime.onInstalled.addListener(() => {
  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create({
      id: "tg-link",
      title: "用 TurboGet 下载此链接",
      contexts: ["link"],
    });
    chrome.contextMenus.create({
      id: "tg-page",
      title: "用 TurboGet 下载当前页面",
      contexts: ["page"],
    });
    chrome.contextMenus.create({
      id: "tg-media",
      title: "用 TurboGet 下载此媒体",
      contexts: ["image", "video", "audio"],
    });
  });
});

chrome.contextMenus.onClicked.addListener(async (info) => {
  const url = info.linkUrl || info.srcUrl || info.pageUrl;
  if (!url || !/^https?:/i.test(url)) return;
  try {
    await sendDownload(url, { referer: info.pageUrl });
  } catch (e) {
    notify("TurboGet 未连接", `请先运行 turboget serve（${e.message}）`);
  }
});

// IDM-style takeover: cancel the browser download and re-route it.
let lastOfflineNotice = 0;

chrome.downloads.onCreated.addListener(async (item) => {
  const s = await getSettings();
  if (!s.takeover) return;
  const url = item.finalUrl || item.url;
  if (!/^https?:/i.test(url)) return;
  if (item.byExtensionId && item.byExtensionId === chrome.runtime.id) return;

  // Never cancel a download we cannot hand off: probe the local API first.
  if (!(await serverOnline())) {
    const now = Date.now();
    if (now - lastOfflineNotice > 5 * 60 * 1000) {
      lastOfflineNotice = now;
      notify("TurboGet 未连接", "本地 serve 未启动，已保留浏览器下载。");
    }
    return;
  }

  // Same URL already in flight: keep one task instead of stacking duplicates.
  const existing = await findActiveTask(url);
  if (existing) {
    try {
      await chrome.downloads.cancel(item.id);
      await chrome.downloads.erase({ id: item.id });
    } catch (e) {
      // the download may already be gone
    }
    notify("TurboGet 已在下载", `同一链接由任务 #${existing.id} 处理，未重复创建。`);
    updateBadge();
    return;
  }

  try {
    await chrome.downloads.cancel(item.id);
    await chrome.downloads.erase({ id: item.id });
  } catch (e) {
    // the download may already be gone
  }
  try {
    await sendDownload(url, { referer: item.referrer });
  } catch (e) {
    let restored = false;
    try {
      await chrome.downloads.download({ url });
      restored = true;
    } catch (e2) {
      // give up; the notification explains what happened
    }
    notify("接管失败", restored ? `已恢复浏览器下载：${e.message}` : `下载未能恢复：${e.message}`);
  }
});

chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  if (msg && msg.type === "download") {
    sendDownload(msg.url, msg.options || {})
      .then((data) => sendResponse({ ok: true, id: data.id }))
      .catch((e) => sendResponse({ ok: false, error: e.message }));
    return true; // async response
  }
  return false;
});
