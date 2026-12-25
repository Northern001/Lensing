// Lensing browser bridge: hands URLs to the local Lensing serve API.
// Works in Edge and Chrome (Manifest V3).

if (typeof importScripts === "function" && !globalThis.LensingChunkSetting) {
  importScripts("chunk_setting.js");
}
if (typeof importScripts === "function" && !globalThis.LensingPdfSniff) {
  importScripts("pdf_sniff.js");
}
const PdfSniff = globalThis.LensingPdfSniff || null;
const { parseChunkKiB, resolveChunkSettings } = globalThis.LensingChunkSetting;

const DEFAULTS = { port: 8765, threads: 8, chunkKiB: 0, takeover: false, token: "" };

async function getSettings() {
  const stored = await chrome.storage.sync.get(null);
  const { merged, toPersist } = resolveChunkSettings(stored, DEFAULTS);
  if (toPersist) {
    try { await chrome.storage.sync.set(toPersist); } catch (e) {}
  }
  return merged;
}

// Builds an API URL with the optional access token (serve --token / GUI 设置).
async function apiUrl(path, params) {
  const s = await getSettings();
  const u = new URL(`http://127.0.0.1:${s.port}${path}`);
  if (params) {
    for (const [k, v] of params) u.searchParams.append(k, v);
  }
  if (s.token) u.searchParams.set("token", s.token);
  return u.toString();
}

async function pingOnce(timeoutMs = 1500) {
  try {
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), timeoutMs);
    const res = await fetch(await apiUrl("/api/ping"), {
      signal: controller.signal,
      cache: "no-store",
    });
    clearTimeout(timer);
    return res.ok;
  } catch (e) {
    return false;
  }
}

// Ask the native messaging host (lensing-gui.exe --native-host) to start the
// desktop app and wait until its local API answers. Used when a submit fails
// with a network error, IDM style.
let ensureInFlight = null;
async function ensureApp() {
  if (ensureInFlight) return ensureInFlight;
  ensureInFlight = new Promise((resolve) => {
    let port = null;
    let done = false;
    const finish = (r) => {
      if (done) return;
      done = true;
      try {
        if (port) port.disconnect();
      } catch (e) {
        // already disconnected
      }
      resolve(r || { ok: false });
    };
    try {
      port = chrome.runtime.connectNative("com.lensing.host");
    } catch (e) {
      finish({ ok: false, error: "本机启动器未注册：双击一次 lensing-gui.exe" });
      return;
    }
    const timer = setTimeout(() => finish({ ok: false, error: "启动超时" }), 15000);
    port.onMessage.addListener((m) => {
      clearTimeout(timer);
      finish(m);
    });
    port.onDisconnect.addListener(() => {
      clearTimeout(timer);
      finish({ ok: false, error: "启动器未注册或已断开（先双击一次 lensing-gui.exe）" });
    });
    try {
      port.postMessage({ cmd: "ensure" });
    } catch (e) {
      finish({ ok: false, error: "启动器通信失败" });
    }
  }).finally(() => {
    setTimeout(() => {
      ensureInFlight = null;
    }, 3000);
  });
  return ensureInFlight;
}

async function serverOnline(timeoutMs = 1500, tryStart = false) {
  if (await pingOnce(timeoutMs)) return true;
  if (!tryStart) return false;
  const up = await ensureApp();
  return !!(up && up.ok && (await pingOnce(timeoutMs)));
}

// ---- Task visibility: toolbar badge + duplicate takeover guard -----------
const BADGE_ALARM = "tg-badge";

async function listActiveTasks() {
  try {
    const res = await fetch(await apiUrl("/api/tasks"), { cache: "no-store" });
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

// Reads the browser's cookies for a URL (including HttpOnly session cookies,
// which page scripts cannot see) so the desktop app downloads private pages as
// the signed-in user. Cookies only travel to the local Lensing API.
async function cookieHeaderFor(url) {
  try {
    if (!chrome.cookies || !/^https?:/i.test(url)) return "";
    const list = await chrome.cookies.getAll({ url });
    return (list || [])
      .map((c) => `${c.name}=${c.value}`)
      .join("; ")
      .replace(/[\r\n]+/g, " ");
  } catch (e) {
    return "";
  }
}

function headerCookie(options) {
  if (!Array.isArray(options.headers)) return "";
  const hit = options.headers.find(([k]) => String(k).toLowerCase() === "cookie");
  return hit ? String(hit[1] || "").replace(/[\r\n]+/g, " ").trim() : "";
}

async function effectiveCookie(url, options) {
  let cookie = String(options.cookie || "").replace(/[\r\n]+/g, " ").trim();
  if (!cookie) cookie = headerCookie(options);
  if (!cookie) cookie = await cookieHeaderFor(url);
  return cookie;
}

async function sendDownload(url, options = {}) {
  const s = await getSettings();
  const params = [];
  params.push(["url", url]);
  params.push(["threads", String(options.threads ?? s.threads)]);
  params.push(["chunk", String(parseChunkKiB(options.chunkKiB ?? s.chunkKiB))]);
  if (options.output) {
    const out = String(options.output).replace(/[\\/:*?"<>|\r\n]+/g, "_").trim().slice(0, 200);
    if (out) params.push(["output", out]);
  }
  if (options.referer) params.push(["header", "Referer: " + options.referer]);
  if (options.audio) params.push(["audio", options.audio]);
  if (Array.isArray(options.headers)) {
    for (const [k, v] of options.headers) params.push(["header", `${k}: ${v}`]);
  }
  const cookie = await effectiveCookie(url, options);
  if (cookie && !headerCookie(options)) params.push(["cookie", cookie]);
  if (options.force) params.push(["force", "1"]);
  let res;
  try {
    res = await fetch(await apiUrl("/api/download", params));
  } catch (e) {
    // App closed: boot it through the native host, then retry once.
    const up = await ensureApp();
    if (!(up && up.ok)) {
      throw new Error(up && up.error ? `Lensing 未运行（${up.error}）` : "Lensing 未运行");
    }
    try {
      res = await fetch(await apiUrl("/api/download", params));
    } catch (e2) {
      throw new Error("Lensing 已启动但连接失败（检查端口与令牌设置）");
    }
  }
  if (!res.ok) {
    if (res.status === 401) throw new Error("API 令牌不匹配（扩展与桌面程序要填一样的令牌）");
    throw new Error(`HTTP ${res.status}`);
  }
  const data = await res.json();
  if (!data.ok) throw new Error(data.error || "API error");
  updateBadge();
  notify("已交给 Lensing", `任务 #${data.id} · 进度见工具栏图标角标`);
  return data;
}

// Asks the local app whether it can actually fetch this URL with the same
// headers/cookies the browser has. The takeover path probes first so that a
// private page answering 404 to anonymous requests (GitHub settings routes do
// this) keeps the browser download instead of losing it.
const EXTRACTOR_HOSTS = [
  "youtube.com", "youtu.be", "x.com", "twitter.com", "instagram.com",
  "tiktok.com", "vimeo.com", "facebook.com", "twitch.tv",
];

function isExtractorPage(url) {
  try {
    const host = new URL(url).hostname.toLowerCase();
    return EXTRACTOR_HOSTS.some(
      (suffix) => host === suffix || host.endsWith("." + suffix)
    );
  } catch (e) {
    return false;
  }
}

// Hands the page URL to the local external extractor (yt-dlp wrapper) and
// lets the desktop app create the task directly. Used by the floating pill on
// YouTube/X and by the popup when no plain media was sniffed.
async function extractPage(url) {
  const params = [["url", url], ["add", "1"]];
  const cookie = await cookieHeaderFor(url);
  if (cookie) params.push(["cookie", cookie]);
  let res;
  try {
    res = await fetch(await apiUrl("/api/extract", params));
  } catch (e) {
    const up = await ensureApp();
    if (!(up && up.ok)) {
      throw new Error(up && up.error ? `Lensing 未运行（${up.error}）` : "Lensing 未运行");
    }
    try {
      res = await fetch(await apiUrl("/api/extract", params));
    } catch (e2) {
      throw new Error("Lensing 已启动但连接失败（检查端口与令牌设置）");
    }
  }
  if (!res.ok) {
    if (res.status === 401) throw new Error("API 令牌不匹配（扩展与桌面程序要填一样的令牌）");
    throw new Error(`HTTP ${res.status}`);
  }
  const data = await res.json();
  if (!data.ok) throw new Error(data.error || "外部提取失败");
  if (!Array.isArray(data.ids) || data.ids.length === 0) {
    throw new Error("外部提取器没有创建任务");
  }
  updateBadge();
  notify("已交给 Lensing", `外部提取任务 #${data.ids[0]} · 进度见工具栏角标`);
  return data;
}

async function probeRemote(url, options = {}) {
  const params = [["url", url]];
  if (options.referer) params.push(["header", "Referer: " + options.referer]);
  if (Array.isArray(options.headers)) {
    for (const [k, v] of options.headers) params.push(["header", `${k}: ${v}`]);
  }
  if (!headerCookie(options)) {
    const cookie = await effectiveCookie(url, options);
    if (cookie) params.push(["cookie", cookie]);
  }
  try {
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), 10000);
    const res = await fetch(await apiUrl("/api/probe", params), {
      signal: controller.signal,
      cache: "no-store",
    });
    clearTimeout(timer);
    if (!res.ok) return { ok: false, error: `HTTP ${res.status}` };
    const data = await res.json();
    if (data && data.ok) return { ok: true, size: data.size || 0 };
    return { ok: false, error: (data && data.error) || "探针失败" };
  } catch (e) {
    return { ok: false, error: "本地 API 未响应" };
  }
}

chrome.runtime.onInstalled.addListener(() => {
  getSettings().catch(() => {});
  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create({
      id: "tg-link",
      title: "用 Lensing 下载此链接",
      contexts: ["link"],
    });
    chrome.contextMenus.create({
      id: "tg-page",
      title: "用 Lensing 下载当前页面",
      contexts: ["page"],
    });
    chrome.contextMenus.create({
      id: "tg-media",
      title: "用 Lensing 下载此媒体",
      contexts: ["image", "video", "audio"],
    });
  });
});

chrome.contextMenus.onClicked.addListener(async (info) => {
  const url = info.linkUrl || info.srcUrl || info.pageUrl;
  if (!url || !/^https?:/i.test(url)) return;
  try {
    const opts = { referer: info.pageUrl };
    if (PdfSniff && PdfSniff.isPdfLinkCandidate(url, "", "", info.linkText || "")) {
      opts.output = PdfSniff.pdfOutputName(url, info.linkText || "", "");
    }
    await sendDownload(url, opts);
  } catch (e) {
    notify("Lensing 未连接", `请先运行 lensing serve（${e.message}）`);
  }
});

// Browser download takeover: cancel the browser download and re-route it.
let lastOfflineNotice = 0;
let lastKeepNotice = 0;

chrome.downloads.onCreated.addListener(async (item) => {
  const s = await getSettings();
  if (!s.takeover) return;
  const url = item.finalUrl || item.url;
  if (!/^https?:/i.test(url)) return;
  if (item.byExtensionId && item.byExtensionId === chrome.runtime.id) return;

  // Never cancel a download we cannot hand off: probe the local API first.
  if (!(await serverOnline(1500, true))) {
    const now = Date.now();
    if (now - lastOfflineNotice > 5 * 60 * 1000) {
      lastOfflineNotice = now;
      notify("Lensing 未连接", "本地 serve 未启动，已保留浏览器下载。");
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
    notify("Lensing 已在下载", `同一链接由任务 #${existing.id} 处理，未重复创建。`);
    updateBadge();
    return;
  }

  // Probe with the browser's cookies before cancelling. Login-only pages such
  // as GitHub settings routes answer 404 to anonymous requests; without this
  // check the original browser download would be cancelled and lost.
  const pf = await probeRemote(url, { referer: item.referrer });
  if (!pf.ok) {
    const now = Date.now();
    if (now - lastKeepNotice > 60 * 1000) {
      lastKeepNotice = now;
      notify("已保留浏览器下载", `Lensing 无法获取此地址（${pf.error}），未取消原下载。`);
    }
    return;
  }

  let fresh = null;
  try {
    [fresh] = await chrome.downloads.search({ id: item.id });
  } catch (e) {
    // the download may already be gone
  }
  if (!fresh || fresh.state !== "in_progress") return;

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

// ---- Media sniffing (Cat Catch style) -----------------------------------
// Observes XHR/media requests per tab and keeps the URLs (m3u8 / mp4 / m4s /
// webm / flv) plus the headers needed to fetch them again (Referer, UA, Cookie).
// Bilibili serves DASH video and audio as two separate .m4s tracks; the popup
// pairs them and Lensing remuxes them with ffmpeg.
const MEDIA_CT_RE =
  /(application\/(vnd\.apple\.mpegurl|x-mpegurl|dash\+xml)|video\/(mp4|webm|x-flv)|audio\/(mp4|mpeg))/i;
const tabMedia = new Map();    // tabId -> Map(url -> entry)
const pendingReq = new Map();  // requestId -> { tabId, headers... }
const MAX_PER_TAB = 80;
const MAX_PENDING = 400;
const SNIFF_TYPES = ["main_frame", "sub_frame", "media", "xmlhttprequest", "other", "object"];
const MEDIA_STORE_KEY = "tabMedia";
const tabBaseUrls = new Map(); // tabId -> main document URL without #fragment

// MV3 service workers are suspended after ~30 s idle; keep the capture list in
// storage.session (memory-backed, cleared when the browser exits) so opening
// the popup after a pause still shows what was sniffed. URLs and headers never
// leave this machine except to the local Lensing API.
let mediaLoaded = false;
let mediaSaveTimer = null;

async function loadMediaStore() {
  if (mediaLoaded) return;
  try {
    if (!chrome.storage.session) return;
    const obj = await chrome.storage.session.get(MEDIA_STORE_KEY);
    const stored = obj[MEDIA_STORE_KEY] || [];
    for (const [tabId, entries] of stored) {
      let m = tabMedia.get(tabId);
      if (!m) {
        m = new Map();
        tabMedia.set(tabId, m);
      }
      for (const [url, entry] of entries) if (!m.has(url)) m.set(url, entry);
    }
  } catch (e) {
    // storage.session may be unavailable on older browsers
  } finally {
    mediaLoaded = true;
    saveMediaStore();
  }
}
const mediaReady = loadMediaStore();

function saveMediaStore() {
  if (mediaSaveTimer) return;
  mediaSaveTimer = setTimeout(() => {
    mediaSaveTimer = null;
    try {
      if (!mediaLoaded || !chrome.storage.session) return;
      const arr = [...tabMedia.entries()].map(([id, m]) => [id, [...m.entries()]]);
      chrome.storage.session.set({ [MEDIA_STORE_KEY]: arr }).catch(() => {});
    } catch (e) {
      // ignore
    }
  }, 400);
}

function urlPath(url) {
  try {
    return new URL(url).pathname.toLowerCase();
  } catch (e) {
    return String(url).split(/[?#]/)[0].toLowerCase();
  }
}

function mediaKind(url, contentType) {
  const path = urlPath(url);
  const ct = String(contentType || "").toLowerCase();
  if (PdfSniff ? PdfSniff.isPdfContentType(ct) || PdfSniff.isPdfUrl(url) : /\.pdf$/.test(path)) return "pdf";
  if (/\.m3u8$/.test(path) || ct.includes("mpegurl")) return "hls";
  if (/\.mpd$/.test(path) || ct.includes("dash+xml")) return "dash";
  if (ct.startsWith("audio/") || /\.(m4a|mp3|aac)$/.test(path)) return "audio";
  if (/\.m4s$/.test(path) && (/(^|[\/_\-])audio([\/_\-.]|$)/i.test(path) || /302\d{2}/.test(path)))
    return "audio";
  return "video";
}

function isMediaResponse(url, contentType, statusCode = 200) {
  if (!/^https?:/i.test(url)) return false;
  if (statusCode && (statusCode < 200 || statusCode >= 400)) return false;
  if (PdfSniff && PdfSniff.isPdfCapture(url, contentType, statusCode)) return true;
  const path = urlPath(url);
  // A .pdf path answering HTML (e.g. a login page) is a web page, never media.
  if (/\.pdf$/.test(path)) return false;
  if (/\.ts$/.test(path)) return false;  // HLS segments: the playlist is enough
  // Match the URL *path*, never the query: Bilibili analytics requests embed media
  // URLs in their query string and answer with a 2-byte "ok".
  if (/\.(m3u8|mpd|mp4|m4s|m4a|webm|flv)$/.test(path)) return true;
  return MEDIA_CT_RE.test(contentType || "");
}

function addCapture(tabId, entry) {
  if (!(tabId >= 0)) return;
  let m = tabMedia.get(tabId);
  if (!m) {
    m = new Map();
    tabMedia.set(tabId, m);
  }
  const prev = m.get(entry.url);
  if (prev) entry.size = Math.max(entry.size || 0, prev.size || 0);
  m.set(entry.url, entry);
  if (m.size > MAX_PER_TAB) m.delete(m.keys().next().value);
  saveMediaStore();
}

function headerValue(headers, name) {
  const h = (headers || []).find((x) => x.name.toLowerCase() === name);
  return h ? h.value : "";
}

chrome.webRequest.onBeforeSendHeaders.addListener(
  (d) => {
    if (!/^https?:/i.test(d.url)) return;
    const entry = {
      tabId: d.tabId,
      referer: headerValue(d.requestHeaders, "referer"),
      origin: headerValue(d.requestHeaders, "origin"),
      cookie: headerValue(d.requestHeaders, "cookie"),
      userAgent: headerValue(d.requestHeaders, "user-agent"),
    };
    pendingReq.set(d.requestId, entry);
    if (pendingReq.size > MAX_PENDING) pendingReq.delete(pendingReq.keys().next().value);
  },
  { urls: ["*://*/*"], types: SNIFF_TYPES },
  ["requestHeaders", "extraHeaders"]
);

chrome.webRequest.onHeadersReceived.addListener(
  (d) => {
    const meta = pendingReq.get(d.requestId);
    pendingReq.delete(d.requestId);
    if (!(d.tabId >= 0)) return;
    const ct = headerValue(d.responseHeaders, "content-type").split(";")[0].trim();
    if (!isMediaResponse(d.url, ct, d.statusCode)) return;
    const len = parseInt(headerValue(d.responseHeaders, "content-length"), 10);
    const cr = headerValue(d.responseHeaders, "content-range");
    const total = /\/(\d+)\s*$/.exec(cr);
    const size = total ? parseInt(total[1], 10) : Number.isFinite(len) ? len : 0;
    const kind = mediaKind(d.url, ct);
    // Analytics endpoints may embed "a.pdf" in their query and answer a tiny stub
    // with a forged Content-Type; real PDF documents are larger than 512 bytes.
    if (kind === "pdf" && size > 0 && size < 512) return;
    addCapture(d.tabId, {
      url: d.url,
      kind,
      contentType: ct,
      size,
      referer: meta?.referer || "",
      origin: meta?.origin || "",
      cookie: meta?.cookie || "",
      userAgent: meta?.userAgent || "",
      ts: Date.now(),
    });
  },
  { urls: ["*://*/*"], types: SNIFF_TYPES },
  ["responseHeaders"]
);

chrome.webRequest.onCompleted.addListener((d) => pendingReq.delete(d.requestId), {
  urls: ["*://*/*"],
});
chrome.webRequest.onErrorOccurred.addListener((d) => pendingReq.delete(d.requestId), {
  urls: ["*://*/*"],
});

chrome.tabs.onRemoved.addListener((tabId) => {
  tabMedia.delete(tabId);
  tabBaseUrls.delete(tabId);
  saveMediaStore();
});
chrome.tabs.onReplaced.addListener((added, removed) => {
  tabMedia.delete(removed);
  tabMedia.delete(added);
  tabBaseUrls.delete(removed);
  tabBaseUrls.delete(added);
  saveMediaStore();
});
// Same-document fragment updates (PDF viewer #page=2, deep links #t=120) keep
// sniffed resources; only a real base-document URL change clears the tab list.
chrome.tabs.onUpdated.addListener((tabId, info) => {
  if (!info || !info.url) return;
  const nextBase = PdfSniff ? PdfSniff.stripHash(info.url) : String(info.url).split("#")[0];
  const prevBase = tabBaseUrls.get(tabId) || "";
  const sameDoc = prevBase
    ? (PdfSniff ? PdfSniff.sameBaseUrl(prevBase, nextBase) : prevBase === nextBase)
    : info.url.includes("#");
  tabBaseUrls.set(tabId, nextBase);
  if (!sameDoc) {
    tabMedia.delete(tabId);
    saveMediaStore();
  }
});

// Best-effort pick for the floating pill: prefer an m4s video+audio pair
// (remuxed by Lensing), then the largest single stream (mp4/hls/...).
function pickBestMedia(entries) {
  const m4s = (e) => /\.m4s$/.test(urlPath(e.url));
  const score = (a, b) =>
    (b.height || 0) - (a.height || 0) ||
    (b.bandwidth || 0) - (a.bandwidth || 0) ||
    (b.size || 0) - (a.size || 0);
  // On mixed pages prefer actual video/audio over large PDFs; fall back to PDF
  // when the page (e.g. an open PDF document) only has PDF resources.
  const nonPdf = entries.filter((e) => e.kind !== "pdf");
  const pool = nonPdf.length ? nonPdf : entries;
  const vids = pool
    .filter((e) => e.kind === "video" && m4s(e) && ((e.size || 0) > 4 || e.height))
    .sort(score);
  const auds = pool.filter((e) => e.kind === "audio" && m4s(e)).sort(score);
  if (vids.length && auds.length) return { video: vids[0], audio: auds[0] };
  const single = pool
    .filter((e) => e.kind !== "audio" && (!m4s(e) || (e.size || 0) > 4))
    .sort(score);
  if (single.length) return { single: single[0] };
  return null;
}

chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  if (msg && msg.type === "tg-ensure") {
    ensureApp()
      .then((r) => sendResponse(r))
      .catch((e) => sendResponse({ ok: false, error: e.message }));
    return true;
  }
  if (msg && msg.type === "tg-has-media") {
    const tabId = sender && sender.tab ? sender.tab.id : -1;
    mediaReady.then(() => {
      const m = tabMedia.get(tabId);
      const has = m ? [...m.values()].some((e) => e.kind !== "audio") : false;
      sendResponse({ ok: true, has });
    });
    return true;
  }
  if (msg && msg.type === "tg-login-sync") {
    (async () => {
      try {
        let value = String(msg.token || "").trim();
        if (msg.service === "aliyun") {
          // 阿里云盘只认 localStorage.token 的整段 JSON；空值/不完整时不能退回 Cookie 覆盖登录库。
          if (!value || !value.includes("access_token")) {
            sendResponse({ ok: false, error: "no login state" });
            return;
          }
        } else if (!value && msg.url) {
          value = await cookieHeaderFor(msg.url);
        }
        if (!value) {
          sendResponse({ ok: false, error: "no login state" });
          return;
        }
        if (msg.service === "xunlei") {
          const cookie = msg.url ? await cookieHeaderFor(msg.url) : "";
          let auth = "";
          let refresh = "";
          if (value.startsWith("{")) {
            try {
              const j = JSON.parse(value);
              auth = j.authorization || "";
              refresh = j.refresh_token || "";
            } catch (e) {}
          }
          if (auth) {
            value = JSON.stringify({
              cookie: cookie || "",
              authorization: auth,
              refresh_token: refresh,
            });
          } else if (cookie) {
            value = cookie;
          }
        }
        const res = await fetch(await apiUrl("/api/netdisk-login", [
          ["service", msg.service],
          ["value", value],
        ]));
        const data = await res.json().catch(() => ({}));
        sendResponse({ ok: !!(data && data.ok), error: data && data.error });
      } catch (e) {
        // App not running: sync quietly next time.
        sendResponse({ ok: false, error: e.message });
      }
    })();
    return true;
  }
  if (msg && msg.type === "tg-extract") {
    const url = msg.url || (sender.tab && sender.tab.url);
    if (!url) {
      sendResponse({ ok: false, error: "没有页面地址" });
      return false;
    }
    extractPage(url)
      .then((data) => sendResponse({ ok: true, id: data.ids[0] }))
      .catch((e) => sendResponse({ ok: false, error: e.message }));
    return true;
  }
  if (msg && msg.type === "tg-panel") {
    const tabId = sender && sender.tab ? sender.tab.id : -1;
    const pageUrl = sender.tab && sender.tab.url;
    mediaReady
      .then(async () => {
        // YouTube/X 等提取站点优先走 yt-dlp：页面嗅探到的 googlevideo 等
        // 单条流常常只有视频轨（没声音），而且绑定抓包时的代理出口 IP、很快过期。
        let extractError = "";
        if (pageUrl && isExtractorPage(pageUrl)) {
          try {
            const data = await extractPage(pageUrl);
            sendResponse({ ok: true, id: data.ids[0] });
            return;
          } catch (e) {
            extractError = `外部提取失败：${e.message}`;
          }
        }
        const m = tabMedia.get(tabId);
        const best = m ? pickBestMedia([...m.values()]) : null;
        if (!best) {
          if (extractError) {
            sendResponse({ ok: false, error: extractError });
            return;
          }
          sendResponse({ ok: false, error: "还没抓到可下载的资源，先播放视频或打开 PDF 再点" });
          return;
        }
        const src = best.video || best.single;
        const headers = [];
        const add = (k, v) => {
          const s = String(v || "").replace(/[\r\n]+/g, " ").trim();
          if (s) headers.push([k, s]);
        };
        add("Referer", src.referer || (sender.tab && sender.tab.url));
        add("User-Agent", src.userAgent);
        add("Origin", src.origin);
        add("Cookie", src.cookie);
        try {
          const opts = { headers };
          if (best.audio) opts.audio = best.audio.url;
          if (src.kind === "pdf" || (PdfSniff && PdfSniff.isPdfUrl(src.url))) {
            opts.output = PdfSniff ? PdfSniff.pdfOutputName(src.url, "", "") : "download.pdf";
          }
          const data = await sendDownload(src.url, opts);
          sendResponse({ ok: true, id: data.id });
        } catch (e) {
          sendResponse({ ok: false, error: `提交失败：${e.message}（Lensing 桌面程序是否在运行？）` });
        }
      })
      .catch((e) => sendResponse({ ok: false, error: e.message }));
    return true;
  }
  if (msg && msg.type === "get-captures") {
    mediaReady
      .then(() => {
        const m = tabMedia.get(Number(msg.tabId));
        const entries = m ? [...m.values()].sort((a, b) => a.ts - b.ts) : [];
        sendResponse({ ok: true, entries });
      })
      .catch(() => sendResponse({ ok: true, entries: [] }));
    return true;
  }
  if (msg && msg.type === "clear-captures") {
    mediaReady.then(() => {
      tabMedia.delete(Number(msg.tabId));
      saveMediaStore();
      sendResponse({ ok: true });
    });
    return true;
  }
  if (msg && msg.type === "download") {
    sendDownload(msg.url, msg.options || {})
      .then((data) => sendResponse({ ok: true, id: data.id }))
      .catch((e) => sendResponse({ ok: false, error: e.message }));
    return true; // async response
  }
  return false;
});
