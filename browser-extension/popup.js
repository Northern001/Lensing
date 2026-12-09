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
  const qs = params ? "?" + new URLSearchParams(params).toString() : "";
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

function mediaName(u) {
  try {
    const p = new URL(u).pathname.split("/").pop() || u;
    return decodeURIComponent(p);
  } catch (e) {
    return u;
  }
}

function renderMedia(urls) {
  const box = $("media");
  if (!urls.length) {
    box.innerHTML = '<p class="muted">未发现 m3u8 / mp4，先播放一下视频再检测</p>';
    return;
  }
  box.innerHTML = urls
    .map((u) => {
      const kind = /\.m3u8?(\?|#|$)/i.test(u) ? "HLS" : "媒体";
      return `<div class="task">
        <div class="task-head">
          <span class="task-name" title="${escapeHtml(u)}">${escapeHtml(mediaName(u))}</span>
          <span class="state">${kind}</span>
        </div>
        <div class="task-meta"><a href="#" class="send-media" data-url="${escapeHtml(u)}">交给 TurboGet</a></div>
      </div>`;
    })
    .join("");
  box.querySelectorAll(".send-media").forEach((a) =>
    a.addEventListener("click", async (ev) => {
      ev.preventDefault();
      try {
        const j = await api("/api/download", {
          url: a.dataset.url,
          threads: $("threads").value,
          chunk: $("chunk").value,
        });
        $("msg").textContent = `已加入队列，任务 #${j.id}`;
        $("msg").className = "msg ok";
        refreshTasks();
      } catch (e) {
        $("msg").textContent = `提交失败：${e.message}`;
        $("msg").className = "msg err";
      }
    })
  );
}

async function scanPage() {
  const box = $("media");
  box.innerHTML = '<p class="muted">检测中…</p>';
  try {
    const tabs = await chrome.tabs.query({ active: true, currentWindow: true });
    const tab = tabs && tabs[0];
    if (!tab || !tab.id) throw new Error("no tab");
    const [res] = await chrome.scripting.executeScript({
      target: { tabId: tab.id },
      func: () => {
        const out = new Set();
        try {
          for (const e of performance.getEntriesByType("resource")) {
            if (/\.(m3u8|mp4|webm|flv)(\?|#|$)/i.test(e.name)) out.add(e.name);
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
        return [...out].filter((u) => /^https?:/i.test(u)).slice(0, 20);
      },
    });
    renderMedia((res && res.result) || []);
  } catch (e) {
    box.innerHTML = '<p class="muted">无法检测此页面（受限页面或没有权限）</p>';
  }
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
    const tabUrl = tabs && tabs[0] && tabs[0].url;
    if (tabUrl && /^https?:/i.test(tabUrl)) $("url").value = tabUrl;
  } catch (e) {
    // not running as an extension page
  }

  $("go").addEventListener("click", submit);
  $("url").addEventListener("keydown", (e) => {
    if (e.key === "Enter") submit();
  });
  $("refresh").addEventListener("click", refreshTasks);
  $("scan").addEventListener("click", scanPage);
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
  setInterval(() => {
    if (!document.hidden) {
      ping();
      refreshTasks();
    }
  }, 1500);
}

document.addEventListener("DOMContentLoaded", init);
