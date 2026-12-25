// Lensing popup: submit URLs, watch tasks, tune settings.
const DEFAULTS = { port: 8765, threads: 8, chunkKiB: 0, takeover: false, token: "" };
const hasChrome = typeof chrome !== "undefined" && chrome.storage && chrome.storage.sync;
const EXT_VERSION =
  typeof chrome !== "undefined" && chrome.runtime && chrome.runtime.getManifest
    ? chrome.runtime.getManifest().version
    : "";

let settings = { ...DEFAULTS };
let appVersion = "";
const $ = (id) => document.getElementById(id);

function verParts(v) {
  const m = String(v || "").replace(/^v/i, "").match(/^(\d+)\.(\d+)\.(\d+)/);
  return m ? [Number(m[1]), Number(m[2]), Number(m[3])] : [0, 0, 0];
}

function cmpVer(a, b) {
  const x = verParts(a);
  const y = verParts(b);
  for (let i = 0; i < 3; i++) if (x[i] !== y[i]) return x[i] - y[i];
  return 0;
}

function setVersionWarning() {
  const box = $("verwarn");
  if (!box) return;
  if (!appVersion || !EXT_VERSION) {
    box.hidden = true;
    return;
  }
  if (cmpVer(appVersion, EXT_VERSION) > 0) {
    box.hidden = false;
    box.innerHTML =
      `桌面程序已更新到 v${escapeHtml(appVersion)}，扩展仍是 v${escapeHtml(EXT_VERSION)}。` +
      `商店版会自动更新；开发者模式请到 <b>edge://extensions</b> 重新加载 Lensing。` +
      ` <a href="https://github.com/Northern001/Lensing/releases" target="_blank">打开发布页</a>`;
  } else if (cmpVer(EXT_VERSION, appVersion) > 0) {
    box.hidden = false;
    box.innerHTML =
      `扩展 v${escapeHtml(EXT_VERSION)} 比桌面程序 v${escapeHtml(appVersion)} 新，` +
      `请更新 Lensing。 <a href="https://github.com/Northern001/Lensing/releases" target="_blank">打开发布页</a>`;
  } else {
    box.hidden = true;
  }
}

async function checkExtensionUpdate() {
  const msg = $("msg");
  msg.className = "msg";
  msg.textContent = "正在检查扩展更新…";
  try {
    const res = await fetch(
      "https://api.github.com/repos/Northern001/Lensing/releases?per_page=5",
      { headers: { Accept: "application/vnd.github+json" }, cache: "no-store" }
    );
    if (!res.ok) throw new Error("HTTP " + res.status);
    const arr = await res.json();
    const rel = (arr || []).find(
      (r) => r && !r.draft && (r.assets || []).some((a) => /win64\.zip$/i.test(a.name || ""))
    );
    if (!rel) throw new Error("没有找到发布版本");
    const latest = String(rel.tag_name || "").replace(/^v/i, "");
    if (cmpVer(latest, EXT_VERSION) > 0) {
      msg.innerHTML =
        `发现扩展 v${escapeHtml(latest)}（当前 v${escapeHtml(EXT_VERSION)}）。` +
        `商店版会自动更新；开发者模式请到 edge://extensions 重新加载 Lensing。` +
        ` <a href="${escapeHtml(rel.html_url || "https://github.com/Northern001/Lensing/releases")}" target="_blank">打开发布页</a>`;
      msg.className = "msg ok";
    } else {
      msg.textContent = `扩展已是最新 v${EXT_VERSION}（商店版由浏览器自动更新）`;
      msg.className = "msg ok";
    }
  } catch (e) {
    msg.textContent = `检查更新失败：${e.message}（GitHub 可能被网络拦截）`;
    msg.className = "msg err";
  }
}

function fmtBytes(n) {
  if (!n) return "0 B";
  const units = ["B", "KiB", "MiB", "GiB"];
  let v = n;
  let i = 0;
  while (v >= 1024 && i < 3) {
    v /= 1024;
    i += 1;
  }
  return `${v.toFixed(i ? 1 : 0)} ${units[i]}`;
}

function stateText(s) {
  return { queued: "排队", running: "下载中", done: "完成", error: "失败", cancelled: "已取消" }[s] || s;
}

function escapeHtml(s) {
  return String(s).replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
}

function fileName(p) {
  return (p || "").split(/[\\/]/).pop() || "download";
}

function selectedChunkKiB() {
  return LensingChunkSetting.parseChunkKiB($("chunk").value);
}

async function loadSettings() {
  if (!hasChrome) return;
  const stored = await chrome.storage.sync.get(null);
  const { merged, toPersist } = LensingChunkSetting.resolveChunkSettings(stored, DEFAULTS);
  settings = merged;
  if (toPersist) {
    try { await chrome.storage.sync.set(toPersist); } catch (e) {}
  }
}

async function saveSettings(patch) {
  settings = { ...settings, ...patch, chunkSettingVersion: LensingChunkSetting.CHUNK_SETTING_VERSION };
  if (hasChrome) await chrome.storage.sync.set(settings);
}

async function api(path, params) {
  const u = new URL(`http://127.0.0.1:${settings.port}${path}`);
  if (params instanceof URLSearchParams) {
    for (const [k, v] of params) u.searchParams.append(k, v);
  } else if (params) {
    for (const [k, v] of Object.entries(params)) u.searchParams.append(k, v);
  }
  if (settings.token) u.searchParams.set("token", settings.token);
  const res = await fetch(u.toString(), { cache: "no-store" });
  if (!res.ok) throw new Error(`HTTP ${res.status}`);
  return res.json();
}

async function ping() {
  try {
    const j = await api("/api/ping");
    $("dot").className = "dot on";
    $("status").textContent = `服务在线 · 端口 ${settings.port}`;
    appVersion = j.version || "";
    $("ver").textContent = EXT_VERSION
      ? `扩展 ${EXT_VERSION} · 程序 v${appVersion}`
      : `v${appVersion}`;
    setVersionWarning();
    return true;
  } catch (e) {
    $("dot").className = "dot off";
    $("status").textContent = `未连接：先运行 lensing serve --port ${settings.port}`;
    appVersion = "";
    $("ver").textContent = "";
    setVersionWarning();
    return false;
  }
}

function syncBadge(tasks) {
  if (!hasChrome || !chrome.action || !chrome.action.setBadgeText) return;
  const active = tasks.filter((t) => t.state === "running" || t.state === "queued").length;
  chrome.action.setBadgeBackgroundColor?.({ color: "#0067C0" });
  chrome.action.setBadgeText({ text: active ? String(active) : "" });
  if (active) chrome.alarms?.create("tg-badge", { periodInMinutes: 0.5 });
  else chrome.alarms?.clear("tg-badge");
}

function renderTasks(tasks) {
  syncBadge(tasks);
  const box = $("tasks");
  if (!tasks.length) {
    box.innerHTML = '<p class="muted">暂无任务</p>';
    return;
  }
  const rows = tasks
    .slice()
    .sort((a, b) => b.id - a.id)
    .slice(0, 6)
    .map((t) => {
      const pct = t.total ? Math.min(100, Math.round((100 * t.done) / t.total)) : 0;
      const cancel =
        t.state === "running" || t.state === "queued"
          ? `<button class="task-cancel" data-id="${t.id}" title="取消">×</button>`
          : "";
      const meta =
        t.state === "done"
          ? `${fmtBytes(t.total)} · ${(Number(t.seconds) || 0).toFixed(1)} s`
          : t.total
            ? `${fmtBytes(t.done)} / ${fmtBytes(t.total)}`
            : `${fmtBytes(t.done)}`;
      const display = fileName(t.output || t.url);
      return `<div class="task ${t.state}">
        <div class="task-head">
          <span class="task-name" title="${escapeHtml(t.url)}">${escapeHtml(display)}</span>
          <span class="state ${t.state}">${stateText(t.state)}</span>${cancel}
        </div>
        <div class="bar"><i style="width:${pct}%"></i></div>
        <div class="task-meta">${meta}</div>
      </div>`;
    });
  box.innerHTML = rows.join("");
  box.querySelectorAll(".task-cancel").forEach((b) =>
    b.addEventListener("click", async () => {
      try {
        await api(`/api/tasks/${b.dataset.id}/cancel`);
        refreshTasks();
      } catch (e) {
        // ignore
      }
    })
  );
}

async function refreshTasks() {
  try {
    const j = await api("/api/tasks");
    renderTasks(j.tasks || []);
  } catch (e) {
    // offline; ping() shows the status
  }
}

let tabInfo = null;
let captured = [];
let scanEntries = [];
let biliProbeStarted = false;

function urlPath(u) {
  try {
    return new URL(u).pathname.toLowerCase();
  } catch (e) {
    return String(u).split(/[?#]/)[0].toLowerCase();
  }
}

function mediaName(u) {
  try {
    const p = new URL(u).pathname.split("/").pop() || u;
    return decodeURIComponent(p);
  } catch (e) {
    return u;
  }
}

function guessKind(u, explicit) {
  if (explicit) return explicit;
  const path = urlPath(u);
  if (/\.pdf$/.test(path)) return "pdf";
  if (/\.m3u8$/.test(path)) return "hls";
  if (/\.mpd$/.test(path)) return "dash";
  if (/\.(m4a|mp3|aac)$/.test(path)) return "audio";
  if (/\.m4s$/.test(path) && /(^|[\/_\-])audio([\/_\-.]|$)|302\d{2}/i.test(path)) return "audio";
  return "video";
}

function qualityText(e) {
  if (e.kind === "hls") return "HLS";
  if (e.kind === "dash") return "DASH";
  if (e.kind === "audio") return "音频";
  if (e.kind === "pdf") return "PDF";
  const h = e.height || 0;
  if (h >= 2160) return "4K";
  if (h >= 1440) return "2K";
  if (h >= 1080) return "1080P";
  if (h >= 720) return "720P";
  if (h >= 480) return "480P";
  if (h > 0) return h + "P";
  return "视频";
}

function cleanTitle(s) {
  return String(s || "")
    .replace(/[\\/:*?"<>|]/g, " ")
    .replace(/\s+/g, " ")
    .trim()
    .slice(0, 80);
}

function pdfHelper() {
  return typeof LensingPdfSniff !== "undefined" ? LensingPdfSniff : null;
}

function isPdfEntry(e) {
  if (!e) return false;
  const P = pdfHelper();
  return e.kind === "pdf" || (P ? P.isPdfUrl(e.url) : /\.pdf$/i.test(urlPath(e.url)));
}

function pdfNameFor(e) {
  const P = pdfHelper();
  if (P) return P.pdfOutputName(e.url, e.title || e.text || "", e.download || "");
  const n = mediaName(e.url);
  return /\.pdf$/i.test(n) ? n : "document.pdf";
}

function entryLabel(e) {
  return isPdfEntry(e) ? pdfNameFor(e) : mediaName(e.url);
}

function addHeaders(p, src, pageUrl) {
  const h = src || {};
  const add = (name, value) => {
    const v = String(value || "").replace(/[\r\n]+/g, " ").trim();
    if (v) p.append("header", `${name}: ${v}`);
  };
  add("Referer", h.referer || pageUrl);
  add("User-Agent", h.userAgent || navigator.userAgent);
  add("Origin", h.origin);
  add("Cookie", h.cookie);
}

function mergedEntries() {
  const map = new Map(captured.map((e) => [e.url, { ...e }]));
  for (const e of scanEntries) {
    const old = map.get(e.url);
    if (!old) {
      map.set(e.url, { ...e, kind: e.kind || guessKind(e.url) });
      continue;
    }
    map.set(e.url, {
      ...e,
      ...old,
      kind: old.kind || e.kind,
      title: old.title || e.title,
      size: old.size || e.size,
      width: old.width || e.width,
      height: old.height || e.height,
      bandwidth: old.bandwidth || e.bandwidth,
      quality: old.quality || e.quality,
    });
  }
  // A PDF opened directly in the browser's built-in viewer blocks script
  // injection; always seed the tab's own PDF URL so it can still be downloaded.
  if (tabInfo?.url && /^https?:\/\//i.test(tabInfo.url)) {
    const P = pdfHelper();
    const tabIsPdf = P ? P.isPdfUrl(tabInfo.url) : /\.pdf$/i.test(urlPath(tabInfo.url));
    if (tabIsPdf && !map.has(tabInfo.url)) {
      map.set(tabInfo.url, { url: tabInfo.url, kind: "pdf", title: tabInfo.title || "" });
    }
  }
  const order = { video: 0, audio: 1, hls: 2, dash: 2, pdf: 3 };
  return [...map.values()].sort(
    (a, b) =>
      (order[a.kind] ?? 4) - (order[b.kind] ?? 4) ||
      (b.height || 0) - (a.height || 0) ||
      (b.size || 0) - (a.size || 0)
  );
}

function pickPair(list) {
  const vids = list.filter(
    (e) => e.kind === "video" && /\.m4s$/.test(urlPath(e.url)) && ((e.size || 0) > 4 || e.height)
  );
  const auds = list.filter((e) => e.kind === "audio" && /\.m4s$/.test(urlPath(e.url)));
  if (!vids.length || !auds.length) return null;
  const best = (arr) =>
    arr
      .slice()
      .sort(
        (a, b) =>
          (b.height || 0) - (a.height || 0) ||
          (b.bandwidth || 0) - (a.bandwidth || 0) ||
          (b.size || 0) - (a.size || 0)
      )[0];
  return { video: best(vids), audio: best(auds) };
}

function baseTitle() {
  const t = cleanTitle(tabInfo?.title || "");
  if (t) return t;
  const first = mergedEntries()[0];
  return cleanTitle(mediaName(first ? first.url : "video").replace(/\.[a-z0-9]+$/i, "")) || "video";
}

async function submitDownload(params, note) {
  // Fall back to the browser's cookies when the sniffed request carried none
  // (e.g. an m3u8 only discovered by scanning the page). The service worker's
  // sendDownload does the same for everything routed through it.
  const hasCookie = [...params.entries()].some(
    ([k, v]) => k === "header" && /^cookie\s*:/i.test(v)
  );
  if (!hasCookie && chrome.cookies) {
    try {
      const list = await chrome.cookies.getAll({ url: params.get("url") });
      const cookie = (list || [])
        .map((c) => `${c.name}=${c.value}`)
        .join("; ")
        .replace(/[\r\n]+/g, " ");
      if (cookie) params.append("cookie", cookie);
    } catch (e) {
      // ignore: downloading without cookies is still worth a try
    }
  }
  const j = await api("/api/download", params);
  $("msg").textContent = `${note}，任务 #${j.id}`;
  $("msg").className = "msg ok";
  refreshTasks();
  return j;
}

// ---- 页面媒体批量选择（1.8.0）：默认全选；1.5 秒自动刷新重绘时保留勾选状态 ----
let currentMedia = [];
let currentPair = null;
const mediaPicked = new Map(); // url -> boolean
let pairPicked = true;
let mediaSending = false;

function isMediaPicked(url) {
  return mediaPicked.has(url) ? mediaPicked.get(url) : true;
}

function updateMediaButton() {
  const b = $("mediasend");
  if (!b) return;
  let n = 0;
  if (currentPair && pairPicked) n += 1;
  for (const e of currentMedia) {
    if (currentPair && pairPicked && (e.url === currentPair.video.url || e.url === currentPair.audio.url)) continue;
    if (isMediaPicked(e.url)) n += 1;
  }
  b.textContent = `下载勾选 (${n})`;
  b.disabled = n === 0 || mediaSending;
}

function selectedMediaItems() {
  const items = [];
  if (currentPair && pairPicked) items.push({ kind: "pair", video: currentPair.video, audio: currentPair.audio });
  for (const e of currentMedia) {
    if (currentPair && pairPicked && (e.url === currentPair.video.url || e.url === currentPair.audio.url)) continue;
    if (isMediaPicked(e.url)) items.push({ kind: "single", entry: e });
  }
  return items.slice(0, 50);
}

async function sendCheckedMedia() {
  const items = selectedMediaItems();
  if (!items.length) return;
  const b = $("mediasend");
  const msg = $("msg");
  mediaSending = true;
  b.disabled = true;
  let ok = 0;
  let fail = 0;
  for (const item of items) {
    try {
      if (item.kind === "pair") {
        const p = new URLSearchParams();
        p.set("url", item.video.url);
        p.set("audio", item.audio.url);
        p.set("threads", $("threads").value);
        p.set("chunk", String(selectedChunkKiB()));
        p.set("output", baseTitle() + ".mp4");
        addHeaders(p, item.video, tabInfo?.url);
        await submitDownload(p, "已加入合并任务");
      } else {
        const entry = item.entry;
        const p = new URLSearchParams();
        p.set("url", entry.url);
        p.set("threads", $("threads").value);
        p.set("chunk", String(selectedChunkKiB()));
        if (isPdfEntry(entry)) p.set("output", pdfNameFor(entry));
        else if (/\.m4s$/.test(urlPath(entry.url)))
          p.set("output", `${baseTitle()}.${entry.kind === "audio" ? "audio" : "video"}.m4s`);
        addHeaders(p, entry, tabInfo?.url);
        await submitDownload(p, "已加入队列");
      }
      ok += 1;
    } catch (e) {
      fail += 1;
    }
  }
  mediaSending = false;
  msg.textContent = `批量提交完成：成功 ${ok} 个${fail ? `，失败 ${fail} 个` : ""}`;
  msg.className = fail ? "msg err" : "msg ok";
  refreshTasks();
  updateMediaButton();
}

function renderMedia(list) {
  const box = $("media");
  if (!list.length) {
    currentMedia = [];
    currentPair = null;
    mediaPicked.clear();
    pairPicked = true;
    box.innerHTML =
      '<p class="muted">会自动列出抓到的 PDF / m3u8 / mpd / mp4 / m4s 和页内 PDF 链接（也可以点「检测当前页」）</p>';
    updateMediaButton();
    return;
  }
  const pair = pickPair(list);
  currentMedia = list;
  currentPair = pair;
  let html = "";
  if (pair) {
    const total = (pair.video.size || 0) + (pair.audio.size || 0);
    const q = qualityText(pair.video);
    const low =
      pair.video.height && pair.video.height <= 480
        ? ` · <span class="warn">当前只抓到 ${q}；登录站点并在播放器选 1080P 后重新播放</span>`
        : "";
    html += `<div class="task pair">
      <div class="task-head">
        <input type="checkbox" class="pick pair-check" ${pairPicked ? "checked" : ""} title="批量下载时勾选本项">
        <span class="task-name">视频 + 音频合并下载</span>
        <span class="state running">${q}</span>
      </div>
      <div class="task-meta">${total ? fmtBytes(total) + " · " : ""}<a href="#" class="send-pair">下载并合并为 MP4</a>${low}</div>
    </div>`;
  }
  html += list
    .map(
      (e) => `<div class="task">
      <div class="task-head">
        <input type="checkbox" class="pick media-check" data-url="${escapeHtml(e.url)}" ${isMediaPicked(e.url) ? "checked" : ""} title="批量下载时勾选本项">
        <span class="task-name" title="${escapeHtml(e.url)}">${escapeHtml(entryLabel(e))}</span>
        <span class="state">${qualityText(e)}</span>
      </div>
      <div class="task-meta">${e.size ? fmtBytes(e.size) + " · " : ""}<a href="#" class="send-media" data-url="${escapeHtml(e.url)}">交给 Lensing</a></div>
    </div>`
    )
    .join("");
  box.innerHTML = html;

  const pairCheck = box.querySelector(".pair-check");
  if (pairCheck) {
    pairCheck.addEventListener("change", () => {
      pairPicked = pairCheck.checked;
      updateMediaButton();
    });
  }
  box.querySelectorAll(".media-check").forEach((c) =>
    c.addEventListener("change", () => {
      mediaPicked.set(c.dataset.url, c.checked);
      updateMediaButton();
    })
  );
  updateMediaButton();

  const pairLink = box.querySelector(".send-pair");
  if (pairLink) {
    pairLink.addEventListener("click", async (ev) => {
      ev.preventDefault();
      try {
        const p = new URLSearchParams();
        p.set("url", pair.video.url);
        p.set("audio", pair.audio.url);
        p.set("threads", $("threads").value);
        p.set("chunk", String(selectedChunkKiB()));
        p.set("output", baseTitle() + ".mp4");
        addHeaders(p, pair.video, tabInfo?.url);
        await submitDownload(p, "已加入合并任务");
      } catch (e) {
        $("msg").textContent = `提交失败：${e.message}`;
        $("msg").className = "msg err";
      }
    });
  }

  box.querySelectorAll(".send-media").forEach((a) =>
    a.addEventListener("click", async (ev) => {
      ev.preventDefault();
      const entry =
        list.find((e) => e.url === a.dataset.url) || { url: a.dataset.url, kind: guessKind(a.dataset.url) };
      try {
        const p = new URLSearchParams();
        p.set("url", entry.url);
        p.set("threads", $("threads").value);
        p.set("chunk", String(selectedChunkKiB()));
        if (isPdfEntry(entry)) p.set("output", pdfNameFor(entry));
        else if (/\.m4s$/.test(urlPath(entry.url)))
          p.set("output", `${baseTitle()}.${entry.kind === "audio" ? "audio" : "video"}.m4s`);
        addHeaders(p, entry, tabInfo?.url);
        await submitDownload(p, "已加入队列");
      } catch (e) {
        $("msg").textContent = `提交失败：${e.message}`;
        $("msg").className = "msg err";
      }
    })
  );
}

function renderMediaFromState() {
  renderMedia(mergedEntries());
}

async function refreshMedia() {
  if (!tabInfo?.id || !hasChrome || !chrome.runtime?.sendMessage) return;
  try {
    const r = await chrome.runtime.sendMessage({ type: "get-captures", tabId: tabInfo.id });
    if (r && r.ok) {
      captured = r.entries || [];
      renderMediaFromState();
    }
  } catch (e) {
    // background not ready
  }
}

async function scanPage(auto = false) {
  if (!tabInfo?.id || !hasChrome || !chrome.scripting) return;
  const box = $("media");
  if (!auto) box.innerHTML = '<p class="muted">检测中…</p>';
  // Run in the page's MAIN world so we can see window.__playinfo__, including
  // overrides installed by userscripts (e.g. Bilibili 1080p unlock scripts).
  const scanFn = () => {
    const out = new Map();
    const pathOf = (u) => {
      try {
        return new URL(u).pathname.toLowerCase();
      } catch (e) {
        return String(u).split(/[?#]/)[0].toLowerCase();
      }
    };
    const add = (u, meta) => {
      if (!/^https?:/i.test(u || "")) return;
      const old = out.get(u) || { url: u };
      out.set(u, { ...old, ...(meta || {}) });
    };
    // Only the URL path counts: analytics URLs embed media URLs in their query.
    try {
      for (const e of performance.getEntriesByType("resource")) {
        if (/\.pdf$/.test(pathOf(e.name))) add(e.name, { kind: "pdf" });
        else if (/\.(m3u8|mpd|mp4|m4s|m4a|webm|flv)$/.test(pathOf(e.name))) add(e.name, {});
      }
    } catch (e) {
      // ignore
    }
    document.querySelectorAll("video, audio, source").forEach((el) => {
      const u = el.currentSrc || el.src;
      if (u) add(u, {});
      el.querySelectorAll("source").forEach((s) => {
        if (s.src) add(s.src, {});
      });
    });
    // Bilibili keeps every quality (URL + width/height) in __playinfo__;
    // use it for quality labels and to prefer the best stream.
    try {
      const pi = window.__playinfo__ && window.__playinfo__.data;
      if (pi && pi.dash) {
        for (const x of pi.dash.video || [])
          if (x.baseUrl)
            add(x.baseUrl, {
              kind: "video",
              width: x.width,
              height: x.height,
              bandwidth: x.bandwidth,
              quality: x.id,
            });
        for (const x of pi.dash.audio || [])
          if (x.baseUrl)
            add(x.baseUrl, { kind: "audio", bandwidth: x.bandwidth, quality: x.id });
      }
    } catch (e) {
      // no playinfo on this page
    }
    // PDF links (<a href/download/type>) and embedded PDFs (<embed>/<object>/<iframe>).
    // Self-contained on purpose: scanFn is serialized into the page's MAIN world.
    const isPdfCt = (ct) => /^application\/(pdf|x-pdf)$/i.test(String(ct || "").split(";")[0].trim());
    const isPdfHref = (u, ct, dl, txt) => {
      if (!/^https?:/i.test(u || "")) return false;
      if (/\.pdf$/.test(pathOf(u))) return true;
      if (isPdfCt(ct)) return true;
      if (/\.pdf$/i.test(String(dl || "").trim())) return true;
      const t = String(txt || "").trim();
      return t.length > 0 && t.length <= 120 && /\.pdf$/i.test(t);
    };
    try {
      document.querySelectorAll("a[href]").forEach((a) => {
        const u = a.href || "";
        const ct = a.getAttribute("type") || "";
        const dl = a.getAttribute("download") || "";
        const txt = String(a.textContent || "").replace(/\s+/g, " ").trim().slice(0, 80);
        if (isPdfHref(u, ct, dl, txt)) add(u, { kind: "pdf", title: txt, download: dl });
      });
    } catch (e) {
      // ignore
    }
    try {
      document.querySelectorAll("embed[src], iframe[src], object[data]").forEach((el) => {
        const raw = el.getAttribute("src") || el.getAttribute("data") || "";
        let u = "";
        try { u = new URL(raw, document.baseURI).href; } catch (e) { return; }
        const tag = (el.tagName || "").toLowerCase();
        const ct = el.getAttribute("type") || "";
        if (/\.pdf$/.test(pathOf(u)) || (tag !== "iframe" && isPdfCt(ct))) {
          add(u, { kind: "pdf" });
        }
      });
    } catch (e) {
      // ignore
    }
    return [...out.values()].slice(0, 120);
  };
  try {
    const target = { tabId: tabInfo.id, allFrames: true };
    let results;
    try {
      results = await chrome.scripting.executeScript({ target, world: "MAIN", func: scanFn });
    } catch (e) {
      // Fallback for browsers without MAIN-world injection.
      results = await chrome.scripting.executeScript({ target, func: scanFn });
    }
    const found = [];
    for (const r of results || []) for (const e of r?.result || []) found.push(e);
    mergeFound(found);
    renderMediaFromState();
    if (tabInfo?.url && tabInfo.url.includes("bilibili.com")) probeBili4k();
  } catch (e) {
    // Built-in PDF viewer pages disallow script injection; render what we have
    // (mergedEntries seeds the tab's own PDF URL when it ends in .pdf).
    renderMediaFromState();
    if (!auto && !mergedEntries().length) {
      box.innerHTML = '<p class="muted">无法检测此页面（受限页面或没有权限）</p>';
    }
  }
}

async function clearMedia() {
  captured = [];
  scanEntries = [];
  try {
    await chrome.runtime.sendMessage({ type: "clear-captures", tabId: tabInfo?.id });
  } catch (e) {
    // ignore
  }
  renderMedia([]);
  biliProbeStarted = false;
}

function mergeFound(found) {
  const map = new Map(scanEntries.map((e) => [e.url, e]));
  for (const e of found) {
    if (!e || !e.url) continue;
    const old = map.get(e.url);
    map.set(e.url, {
      ...(old || {}),
      ...e,
      kind: e.kind || old?.kind || guessKind(e.url),
    });
  }
  scanEntries = [...map.values()].slice(0, 80);
}

// Ask Bilibili's playurl API for the best quality (up to 4K/qn=120). The page
// player often requests only 1080p or lower; this is how downloader plugins
// expose 4K. Runs in the page's MAIN world so the request carries its cookies.
async function probeBili4k() {
  if (biliProbeStarted || !tabInfo?.id) return;
  biliProbeStarted = true;
  const target = { tabId: tabInfo.id };
  const toEntries = (dash) => {
    const out = [];
    for (const x of dash?.video || [])
      if (x.baseUrl)
        out.push({ url: x.baseUrl, kind: "video", width: x.width, height: x.height,
                   bandwidth: x.bandwidth, quality: x.id });
    for (const x of dash?.audio || [])
      if (x.baseUrl)
        out.push({ url: x.baseUrl, kind: "audio", bandwidth: x.bandwidth, quality: x.id });
    return out;
  };
  try {
    const [r] = await chrome.scripting.executeScript({
      target,
      world: "MAIN",
      func: async () => {
        const st = window.__INITIAL_STATE__;
        const bvid = st && st.bvid;
        const cid = st && st.videoData && st.videoData.cid;
        if (!bvid || !cid) return [];
        try {
          const u = `https://api.bilibili.com/x/player/playurl?bvid=${encodeURIComponent(bvid)}` +
                    `&cid=${cid}&qn=120&fnval=4048&fourk=1&platform=pc&high_quality=1`;
          const resp = await fetch(u, { credentials: "include" });
          const j = await resp.json();
          const dash = j && j.code === 0 && j.data && j.data.dash;
          if (!dash) return [];
          window.__tg4kCache = { ts: Date.now(), video: dash.video || [], audio: dash.audio || [] };
          const out = [];
          for (const x of dash.video || [])
            if (x.baseUrl)
              out.push({ url: x.baseUrl, kind: "video", width: x.width, height: x.height,
                         bandwidth: x.bandwidth, quality: x.id });
          for (const x of dash.audio || [])
            if (x.baseUrl)
              out.push({ url: x.baseUrl, kind: "audio", bandwidth: x.bandwidth, quality: x.id });
          return out;
        } catch (e) {
          return [];
        }
      },
    });
    const direct = Array.isArray(r?.result) ? r.result : [];
    if (direct.length) {
      mergeFound(direct);
      renderMediaFromState();
    }
  } catch (e) {
    // API/CORS blocked; the page's own playinfo is still used
  }
  // Some browsers do not await async executeScript results; read the cache too.
  const readCache = async () => {
    try {
      const [r] = await chrome.scripting.executeScript({
        target,
        world: "MAIN",
        func: () => {
          const c = window.__tg4kCache;
          if (!c || (!c.video && !c.audio)) return [];
          const out = [];
          for (const x of c.video || [])
            if (x.baseUrl)
              out.push({ url: x.baseUrl, kind: "video", width: x.width, height: x.height,
                         bandwidth: x.bandwidth, quality: x.id });
          for (const x of c.audio || [])
            if (x.baseUrl)
              out.push({ url: x.baseUrl, kind: "audio", bandwidth: x.bandwidth, quality: x.id });
          return out;
        },
      });
      const arr = Array.isArray(r?.result) ? r.result : [];
      if (arr.length) {
        mergeFound(arr);
        renderMediaFromState();
      }
    } catch (e) {
      // ignore
    }
  };
  setTimeout(readCache, 1200);
  setTimeout(readCache, 2600);
}

async function submit() {
  const url = $("url").value.trim();
  const msg = $("msg");
  msg.className = "msg";
  if (!/^https?:\/\//i.test(url)) {
    msg.textContent = "请输入 http(s) 链接";
    msg.classList.add("err");
    return;
  }
  $("go").disabled = true;
  try {
    // The service worker attaches the browser's cookies (login-only links)
    // and boots the desktop app when it is closed.
    const r = await chrome.runtime.sendMessage({
      type: "download",
      url,
      options: {
        threads: Number($("threads").value) || undefined,
        chunkKiB: selectedChunkKiB(),
      },
    });
    if (!r || !r.ok) throw new Error((r && r.error) || "提交失败");
    msg.textContent = `已加入队列，任务 #${r.id}`;
    msg.classList.add("ok");
    await saveSettings({ threads: Number($("threads").value), chunkKiB: selectedChunkKiB() });
    refreshTasks();
    ping();
  } catch (e) {
    const hint = /401|令牌/.test(String(e.message)) ? "检查令牌是否一致" : "检查 serve 是否在运行";
    msg.textContent = `提交失败：${e.message}（${hint}）`;
    msg.classList.add("err");
  } finally {
    $("go").disabled = false;
  }
}

// ---- Page links: batch download every http(s) link on the page -----------
let pageLinks = [];

function downloadish(url) {
  return /\.(zip|7z|rar|pdf|iso|img|exe|msi|apk|dmg|tar|gz|xz|bz2|bin|mp4|m4s|m3u8|mpd|mkv|webm|flv|avi|mp3|flac|wav|m4a|docx?|xlsx?|pptx?|epub|txt|csv)$/i.test(
    urlPath(url)
  );
}

async function scanLinks() {
  if (!tabInfo?.id || !hasChrome || !chrome.scripting) return;
  const box = $("pagelinks");
  box.innerHTML = '<p class="muted">扫描中…</p>';
  try {
    const results = await chrome.scripting.executeScript({
      target: { tabId: tabInfo.id, allFrames: true },
      func: () => {
        const out = new Map();
        for (const a of document.links) {
          const href = a.href || "";
          if (!/^https?:/i.test(href)) continue;
          if (!out.has(href)) {
            out.set(href, {
              text: String(a.textContent || "").replace(/\s+/g, " ").trim().slice(0, 80),
              type: a.getAttribute("type") || "",
              download: a.getAttribute("download") || "",
            });
          }
          if (out.size >= 300) break;
        }
        return [...out.entries()].map(([url, m]) => ({ url, ...m }));
      },
    });
    const seen = new Set();
    pageLinks = [];
    for (const r of results || []) {
      for (const l of r?.result || []) {
        if (seen.has(l.url)) continue;
        seen.add(l.url);
        const P = pdfHelper();
        const isPdf = P
          ? P.isPdfLinkCandidate(l.url, l.type, l.download, l.text)
          : /\.pdf$/i.test(urlPath(l.url));
        pageLinks.push({
          url: l.url,
          text: l.text,
          download: l.download || "",
          pdf: isPdf,
          file: downloadish(l.url) || isPdf,
        });
        if (pageLinks.length >= 200) break;
      }
    }
    renderLinks();
  } catch (e) {
    box.innerHTML = '<p class="muted">无法扫描此页面（受限页面或没有权限）</p>';
  }
}

function renderLinks() {
  const box = $("pagelinks");
  if (!pageLinks.length) {
    box.innerHTML = '<p class="muted">没有找到 http(s) 链接</p>';
    updateLinkButton();
    return;
  }
  box.innerHTML =
    '<div class="task">' +
    pageLinks
      .map(
        (l, i) => `<div class="linkrow">
        <input type="checkbox" data-i="${i}" ${l.file ? "checked" : ""}>
        <div class="lmeta">
          <div class="lname" title="${escapeHtml(l.url)}">${escapeHtml(l.text || mediaName(l.url))}</div>
          <div class="lurl" title="${escapeHtml(l.url)}">${escapeHtml(l.url)}</div>
        </div>
      </div>`
      )
      .join("") +
    "</div>";
  updateLinkButton();
}

function checkedLinks() {
  const box = $("pagelinks");
  const out = [];
  for (const c of box.querySelectorAll("input[type=checkbox]")) {
    if (c.checked) {
      const l = pageLinks[Number(c.dataset.i)];
      if (l) out.push(l);
    }
  }
  return out;
}

function updateLinkButton() {
  const n = checkedLinks().length;
  const b = $("linkssend");
  if (!b) return;
  b.textContent = `下载勾选 (${n})`;
  b.disabled = n === 0;
}

async function sendCheckedLinks() {
  const picked = checkedLinks().slice(0, 50);
  if (!picked.length) return;
  const b = $("linkssend");
  const msg = $("msg");
  b.disabled = true;
  let ok = 0;
  let fail = 0;
  for (const l of picked) {
    try {
      // Route through the service worker: it attaches the browser's cookies
      // (login-only links) and can boot the desktop app when it is closed.
      const r = await chrome.runtime.sendMessage({
        type: "download",
        url: l.url,
        options: {
          referer: tabInfo?.url || "",
          threads: Number($("threads").value) || undefined,
          chunkKiB: selectedChunkKiB(),
          ...(l.pdf ? { output: pdfNameFor({ url: l.url, title: l.text, download: l.download }) } : {}),
        },
      });
      if (r && r.ok) ok += 1;
      else fail += 1;
    } catch (e) {
      fail += 1;
    }
  }
  msg.textContent = `批量提交完成：成功 ${ok} 个${fail ? `，失败 ${fail} 个` : ""}`;
  msg.className = fail ? "msg err" : "msg ok";
  refreshTasks();
  updateLinkButton();
}

async function init() {
  await loadSettings();
  $("port").value = settings.port;
  $("token").value = settings.token || "";
  $("threads").value = String(settings.threads);
  $("chunk").value = String(settings.chunkKiB);
  $("takeover").checked = !!settings.takeover;

  try {
    const tabs = await chrome.tabs.query({ active: true, currentWindow: true });
    tabInfo = (tabs && tabs[0]) || null;
    const tabUrl = tabInfo && tabInfo.url;
    if (tabUrl && /^https?:/i.test(tabUrl)) $("url").value = tabUrl;
  } catch (e) {
    // not running as an extension page
  }

  $("go").addEventListener("click", submit);
  $("url").addEventListener("keydown", (e) => {
    if (e.key === "Enter") submit();
  });
  $("refresh").addEventListener("click", refreshTasks);
  $("scan").addEventListener("click", () => scanPage(false));
  $("clear").addEventListener("click", clearMedia);
  $("links").addEventListener("click", scanLinks);
  $("linkssend").addEventListener("click", sendCheckedLinks);
  $("pagelinks").addEventListener("change", updateLinkButton);
  $("mediasend").addEventListener("click", sendCheckedMedia);
  $("checkupd").addEventListener("click", (e) => {
    e.preventDefault();
    checkExtensionUpdate();
  });
  $("takeover").addEventListener("change", async () => {
    await saveSettings({ takeover: $("takeover").checked });
  });
  $("port").addEventListener("change", async () => {
    const p = Math.max(1, Math.min(65535, Number($("port").value) || 8765));
    $("port").value = p;
    await saveSettings({ port: p });
    if (await ping()) refreshTasks();
  });
  $("token").addEventListener("change", async () => {
    const t = $("token").value.trim();
    $("token").value = t;
    await saveSettings({ token: t });
    if (await ping()) refreshTasks();
  });

  await ping();
  await refreshTasks();
  await refreshMedia();
  scanPage(true);
  setInterval(() => {
    if (!document.hidden) {
      ping();
      refreshTasks();
      refreshMedia();
    }
  }, 1500);
}

document.addEventListener("DOMContentLoaded", init);
