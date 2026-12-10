// TurboGet popup: submit URLs, watch tasks, tune settings.
const DEFAULTS = { port: 8765, threads: 8, chunkKiB: 1024, takeover: false };
const hasChrome = typeof chrome !== "undefined" && chrome.storage && chrome.storage.sync;

let settings = { ...DEFAULTS };
const $ = (id) => document.getElementById(id);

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

async function loadSettings() {
  if (hasChrome) settings = { ...DEFAULTS, ...(await chrome.storage.sync.get(DEFAULTS)) };
}

async function saveSettings(patch) {
  settings = { ...settings, ...patch };
  if (hasChrome) await chrome.storage.sync.set(settings);
}

async function api(path, params) {
  let qs = "";
  if (params instanceof URLSearchParams) qs = "?" + params.toString();
  else if (params) qs = "?" + new URLSearchParams(params).toString();
  const res = await fetch(`http://127.0.0.1:${settings.port}${path}${qs}`, { cache: "no-store" });
  if (!res.ok) throw new Error(`HTTP ${res.status}`);
  return res.json();
}

async function ping() {
  try {
    const j = await api("/api/ping");
    $("dot").className = "dot on";
    $("status").textContent = `服务在线 · 端口 ${settings.port}`;
    $("ver").textContent = "v" + j.version;
    return true;
  } catch (e) {
    $("dot").className = "dot off";
    $("status").textContent = `未连接：先运行 turboget serve --port ${settings.port}`;
    $("ver").textContent = "";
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
          ? `${fmtBytes(t.total)} · ${Number(t.seconds).toFixed(1)} s`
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
let scanUrls = [];

function mediaName(u) {
  try {
    const p = new URL(u).pathname.split("/").pop() || u;
    return decodeURIComponent(p);
  } catch (e) {
    return u;
  }
}

function guessKind(u) {
  const path = String(u).split(/[?#]/)[0].toLowerCase();
  if (/\.m3u8$/.test(path)) return "hls";
  if (/\.(m4a|mp3|aac)$/.test(path)) return "audio";
  if (/\.m4s$/.test(path) && /(^|[\/_\-])audio([\/_\-.]|$)|302\d{2}/i.test(u)) return "audio";
  return "video";
}

function kindText(kind) {
  return kind === "hls" ? "HLS" : kind === "audio" ? "音频" : "视频";
}

function cleanTitle(s) {
  return String(s || "")
    .replace(/[\\/:*?"<>|]/g, " ")
    .replace(/\s+/g, " ")
    .trim()
    .slice(0, 80);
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
  const map = new Map(captured.map((e) => [e.url, e]));
  for (const u of scanUrls) if (!map.has(u)) map.set(u, { url: u, kind: guessKind(u), size: 0 });
  const order = { video: 0, audio: 1, hls: 2 };
  return [...map.values()].sort(
    (a, b) => (order[a.kind] ?? 3) - (order[b.kind] ?? 3) || (b.size || 0) - (a.size || 0)
  );
}

function pickPair(list) {
  const vids = list.filter((e) => e.kind === "video" && /\.m4s(\?|#|$)/i.test(e.url));
  const auds = list.filter((e) => e.kind === "audio" && /\.m4s(\?|#|$)/i.test(e.url));
  if (!vids.length || !auds.length) return null;
  const biggest = (arr) => arr.slice().sort((a, b) => (b.size || 0) - (a.size || 0))[0];
  return { video: biggest(vids), audio: biggest(auds) };
}

function baseTitle() {
  const t = cleanTitle(tabInfo?.title || "");
  if (t) return t;
  const first = mergedEntries()[0];
  return cleanTitle(mediaName(first ? first.url : "video").replace(/\.[a-z0-9]+$/i, "")) || "video";
}

async function submitDownload(params, note) {
  const j = await api("/api/download", params);
  $("msg").textContent = `${note}，任务 #${j.id}`;
  $("msg").className = "msg ok";
  refreshTasks();
  return j;
}

function renderMedia(list) {
  const box = $("media");
  if (!list.length) {
    box.innerHTML =
      '<p class="muted">播放视频后会自动列出抓到的 m3u8 / mp4 / m4s（也可以点「检测当前页」）</p>';
    return;
  }
  const pair = pickPair(list);
  let html = "";
  if (pair) {
    const total = (pair.video.size || 0) + (pair.audio.size || 0);
    html += `<div class="task pair">
      <div class="task-head">
        <span class="task-name">视频 + 音频合并下载</span>
        <span class="state running">合并</span>
      </div>
      <div class="task-meta">${total ? fmtBytes(total) + " · " : ""}<a href="#" class="send-pair">下载并合并为 MP4</a></div>
    </div>`;
  }
  html += list
    .map(
      (e) => `<div class="task">
      <div class="task-head">
        <span class="task-name" title="${escapeHtml(e.url)}">${escapeHtml(mediaName(e.url))}</span>
        <span class="state">${kindText(e.kind)}</span>
      </div>
      <div class="task-meta">${e.size ? fmtBytes(e.size) + " · " : ""}<a href="#" class="send-media" data-url="${escapeHtml(e.url)}">交给 TurboGet</a></div>
    </div>`
    )
    .join("");
  box.innerHTML = html;

  const pairLink = box.querySelector(".send-pair");
  if (pairLink) {
    pairLink.addEventListener("click", async (ev) => {
      ev.preventDefault();
      try {
        const p = new URLSearchParams();
        p.set("url", pair.video.url);
        p.set("audio", pair.audio.url);
        p.set("threads", $("threads").value);
        p.set("chunk", $("chunk").value);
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
        p.set("chunk", $("chunk").value);
        if (/\.m4s(\?|#|$)/i.test(entry.url))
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
  try {
    const results = await chrome.scripting.executeScript({
      target: { tabId: tabInfo.id, allFrames: true },
      func: () => {
        const out = new Set();
        try {
          for (const e of performance.getEntriesByType("resource")) {
            if (/\.(m3u8|mp4|m4s|m4a|webm|flv)(\?|#|$)/i.test(e.name)) out.add(e.name);
          }
        } catch (e) {
          // ignore
        }
        document.querySelectorAll("video, audio, source").forEach((el) => {
          const u = el.currentSrc || el.src;
          if (u) out.add(u);
          el.querySelectorAll("source").forEach((s) => {
            if (s.src) out.add(s.src);
          });
        });
        return [...out].filter((u) => /^https?:/i.test(u)).slice(0, 30);
      },
    });
    const found = [];
    for (const r of results || []) for (const u of r?.result || []) found.push(u);
    scanUrls = [...new Set([...scanUrls, ...found])].slice(0, 40);
    renderMediaFromState();
  } catch (e) {
    if (!auto) box.innerHTML = '<p class="muted">无法检测此页面（受限页面或没有权限）</p>';
  }
}

async function clearMedia() {
  captured = [];
  scanUrls = [];
  try {
    await chrome.runtime.sendMessage({ type: "clear-captures", tabId: tabInfo?.id });
  } catch (e) {
    // ignore
  }
  renderMedia([]);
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
    const j = await api("/api/download", {
      url,
      threads: $("threads").value,
      chunk: $("chunk").value,
    });
    msg.textContent = `已加入队列，任务 #${j.id}`;
    msg.classList.add("ok");
    await saveSettings({ threads: Number($("threads").value), chunkKiB: Number($("chunk").value) });
    refreshTasks();
  } catch (e) {
    msg.textContent = `提交失败：${e.message}（检查 serve 是否在运行）`;
    msg.classList.add("err");
  } finally {
    $("go").disabled = false;
  }
}

async function init() {
  await loadSettings();
  $("port").value = settings.port;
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
  $("takeover").addEventListener("change", async () => {
    await saveSettings({ takeover: $("takeover").checked });
  });
  $("port").addEventListener("change", async () => {
    const p = Math.max(1, Math.min(65535, Number($("port").value) || 8765));
    $("port").value = p;
    await saveSettings({ port: p });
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
