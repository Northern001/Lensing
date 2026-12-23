// Behavioral tests for the extension chunk-size setting and legacy storage migration.
// Runs in Node (no browser needed): loads pure helpers and executes real background.js in a vm sandbox
// with an in-memory chrome.storage.sync mock and a recording fetch mock.
// Usage: node tests/ext_chunk_setting_test.cjs
"use strict";

const assert = require("assert");
const fs = require("fs");
const path = require("path");
const vm = require("vm");

const ROOT = path.resolve(__dirname, "..");
const EXT = path.join(ROOT, "browser-extension");

let passed = 0;
let failed = 0;
const failures = [];

function check(cond, name, detail) {
  if (cond) {
    passed++;
    console.log("PASS " + name);
  } else {
    failed++;
    const msg = name + (detail !== undefined ? "  [" + String(detail) + "]" : "");
    failures.push(msg);
    console.log("FAIL " + msg);
  }
}

// 1) Pure helper module (may not exist before the fix — record as failure and keep going).
let helpers = null;
try {
  helpers = require(path.join(EXT, "chunk_setting.js"));
} catch (e) {
  check(false, "chunk_setting.js loads in Node", e.message);
}
if (helpers) {
  check(typeof helpers.parseChunkKiB === "function" && typeof helpers.resolveChunkSettings === "function",
    "chunk_setting.js exports pure helpers");

  check(helpers.parseChunkKiB(0) === 0 && helpers.parseChunkKiB("0") === 0 &&
        helpers.parseChunkKiB("abc") === 0 && helpers.parseChunkKiB(-3) === 0 &&
        helpers.parseChunkKiB(70000) === 65536,
    "parseChunkKiB preserves 0 and clamps invalid values");

  const defaults = { port: 8765, threads: 8, chunkKiB: 0, takeover: false, token: "" };
  const r1 = helpers.resolveChunkSettings({ port: 8765, threads: 8, chunkKiB: 1024 }, defaults);
  check(r1.merged.chunkKiB === 0 && r1.toPersist && r1.toPersist.chunkKiB === 0 &&
        r1.toPersist.chunkSettingVersion === helpers.CHUNK_SETTING_VERSION,
    "legacy default chunkKiB=1024 migrates to auto (0) once");

  // Apply persisted patch and re-run: migrated user must stay at 0 and not write again.
  const persistedAfter1 = Object.assign({ chunkKiB: 1024 }, r1.toPersist);
  const r2 = helpers.resolveChunkSettings(persistedAfter1, defaults);
  check(r2.merged.chunkKiB === 0 && r2.toPersist === null,
    "migration is idempotent and does not overwrite later on each read");

  const rLegacyCustom = helpers.resolveChunkSettings({ chunkKiB: 512 }, defaults);
  check(rLegacyCustom.merged.chunkKiB === 512, "legacy explicit non-default 512 KiB is preserved");

  const rFresh = helpers.resolveChunkSettings({}, defaults);
  check(rFresh.merged.chunkKiB === 0, "fresh install defaults to auto (0)");

  const rExplicit1024 = helpers.resolveChunkSettings({ chunkKiB: 1024, chunkSettingVersion: helpers.CHUNK_SETTING_VERSION }, defaults);
  check(rExplicit1024.merged.chunkKiB === 1024,
    "explicit 1 MiB chosen AFTER migration is not overwritten back to auto");
}

// 2) Execute real background.js in a vm sandbox with mocked chrome APIs.
function makeEventStub() {
  return { addListener() {}, removeListener() {}, hasListener() { return false; } };
}

function makeGenericStub() {
  const fn = function () { return undefined; };
  return new Proxy(fn, {
    get(target, prop) {
      if (prop === "then") return undefined; // never look like a Promise/thenable
      if (prop === Symbol.toPrimitive) return () => "";
      return makeGenericStub();
    },
    apply() { return makeGenericStub(); },
    set() { return true; },
  });
}

async function runBackgroundScenario(initialStorage) {
  const store = Object.assign({}, initialStorage);
  const sync = {
    get(keys) {
      if (keys === null || keys === undefined) return Promise.resolve(Object.assign({}, store));
      if (Array.isArray(keys)) {
        const out = {};
        for (const k of keys) if (Object.prototype.hasOwnProperty.call(store, k)) out[k] = store[k];
        return Promise.resolve(out);
      }
      if (typeof keys === "object") {
        const out = {};
        for (const k of Object.keys(keys)) {
          out[k] = Object.prototype.hasOwnProperty.call(store, k) ? store[k] : keys[k];
        }
        return Promise.resolve(out);
      }
      if (typeof keys === "string") {
        return Promise.resolve(Object.prototype.hasOwnProperty.call(store, keys) ? { [keys]: store[keys] } : {});
      }
      return Promise.resolve({});
    },
    set(items) {
      for (const k of Object.keys(items || {})) store[k] = items[k];
      return Promise.resolve();
    },
    remove(keys) {
      for (const k of (Array.isArray(keys) ? keys : [keys])) delete store[k];
      return Promise.resolve();
    },
  };

  const fetchedUrls = [];
  const chromeStub = makeGenericStub();
  const chrome = new Proxy(chromeStub, {
    get(target, prop) {
      if (prop === "storage") return { sync, session: { get: () => Promise.resolve({}), set: () => Promise.resolve(), remove: () => Promise.resolve() } };
      if (prop === "runtime") {
        const base = makeGenericStub();
        return new Proxy(base, {
          get(t, p) {
            if (p === "onInstalled" || p === "onStartup" || p === "onMessage" || p === "onConnect" || p === "onSuspend" || p === "onSuspendCanceled") return makeEventStub();
            if (p === "getURL") return (p2) => "chrome-extension://testext/" + p2;
            if (p === "getManifest") return () => ({ version: "test" });
            if (p === "id") return "testext";
            return t[p] !== undefined ? t[p] : makeGenericStub();
          },
          apply() { return makeGenericStub(); },
        });
      }
      const v = target[prop];
      return v;
    },
  });

  const fetchMock = async (url) => {
    fetchedUrls.push(String(url));
    return {
      ok: true,
      status: 200,
      json: async () => ({ ok: true, id: 99, version: "1.8.6" }),
      text: async () => JSON.stringify({ ok: true }),
      headers: { get: () => null },
    };
  };

  const sandbox = {
    console,
    URL,
    URLSearchParams,
    Promise,
    Object,
    Array,
    String,
    Number,
    Math,
    JSON,
    RegExp,
    Error,
    TypeError,
    Set,
    Map,
    setTimeout,
    clearTimeout,
    setInterval,
    clearInterval,
    chrome,
    fetch: fetchMock,
    AbortController: global.AbortController,
    self: null,
    globalThis: null,
    importScripts(file) {
      const code = fs.readFileSync(path.join(EXT, file), "utf8");
      vm.runInContext(code, ctx, { filename: file });
    },
  };
  sandbox.self = sandbox;
  sandbox.globalThis = sandbox;
  const ctx = vm.createContext(sandbox);
  const bgCode = fs.readFileSync(path.join(EXT, "background.js"), "utf8");
  vm.runInContext(bgCode, ctx, { filename: "background.js" });

  return {
    store,
    fetchedUrls,
    async getSettings() { return vm.runInContext("getSettings()", ctx); },
    async sendDownload(url, options) { return vm.runInContext("sendDownload", ctx)(url, options || {}); },
  };
}

(async () => {
  // Legacy user whose chrome.storage.sync still holds old default chunkKiB=1024.
  const legacyStore = { port: 8765, threads: 8, chunkKiB: 1024, takeover: false, token: "" };
  const sc = await runBackgroundScenario(legacyStore);
  const s = await sc.getSettings();
  check(s.chunkKiB === 0 && sc.store.chunkKiB === 0 && sc.store.chunkSettingVersion > 0,
    "real background.js getSettings() migrates legacy stored 1024 to 0 and persists it",
    JSON.stringify({ got: s.chunkKiB, storedChunk: sc.store.chunkKiB }));

  await sc.sendDownload("http://example.test/a.bin", {});
  const lastUrl = new URL(sc.fetchedUrls[sc.fetchedUrls.length - 1]);
  check(lastUrl.searchParams.get("chunk") === "0",
    "sendDownload() sends chunk=0 (auto) to local API by default after migration",
    "chunk=" + lastUrl.searchParams.get("chunk"));

  // User explicitly selects 1 MiB after migration -> respected, no re-migration.
  sc.store.chunkKiB = 1024;
  await sc.sendDownload("http://example.test/b.bin", {});
  const url2 = new URL(sc.fetchedUrls[sc.fetchedUrls.length - 1]);
  check(url2.searchParams.get("chunk") === "1024",
    "explicit chunkKiB=1024 after migration is sent as chunk=1024, not forced back to auto",
    "chunk=" + url2.searchParams.get("chunk"));

  const popupHtml = fs.readFileSync(path.join(EXT, "popup.html"), "utf8");
  check(/<option[^>]*value="0"[^>]*>/.test(popupHtml), 'popup.html chunk dropdown has an Auto option with value="0"');

  const popupJs = fs.readFileSync(path.join(EXT, "popup.js"), "utf8");
  check(!popupJs.includes('Number($("chunk").value) || undefined'),
    "popup.js no longer drops value 0 via Number(...) || undefined");

  console.log(`\next chunk settings: ${passed} passed, ${failed} failed`);
  if (failed > 0) {
    process.exit(1);
  }
})().catch((e) => {
  console.error("uncaught test error:", e && e.stack ? e.stack : e);
  process.exit(1);
});
