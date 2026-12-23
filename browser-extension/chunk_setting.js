// Pure helpers for the extension chunk-size setting: auto (0) by default with a one-time
// migration for legacy storage values. Shared by background.js and popup.js, testable in Node.
(function (root) {
  "use strict";

  const CHUNK_SETTING_VERSION = 2;

  function parseChunkKiB(value) {
    if (value === undefined || value === null || value === "") return 0;
    const n = Number(value);
    if (!Number.isFinite(n) || n < 0) return 0;
    return Math.min(65536, Math.floor(n));
  }

  // stored = raw object from chrome.storage.sync.get(null) (NOT pre-filled with DEFAULTS, so we
  // can tell "never set" from an explicit value). Returns { merged, toPersist }:
  // - toPersist is null when nothing needs writing;
  // - otherwise it is a partial patch for chrome.storage.sync.set(...).
  function resolveChunkSettings(stored, defaults) {
    const s = stored || {};
    const ver = Number(s.chunkSettingVersion) || 0;
    let chunkKiB;
    if (ver >= CHUNK_SETTING_VERSION) {
      chunkKiB = s.chunkKiB === undefined
        ? parseChunkKiB(defaults.chunkKiB)
        : parseChunkKiB(s.chunkKiB);
    } else {
      // Legacy default was fixed 1024 KiB: move old default to auto once; keep explicit 512/2048 etc.
      chunkKiB = (s.chunkKiB === undefined || Number(s.chunkKiB) === 1024)
        ? 0
        : parseChunkKiB(s.chunkKiB);
    }
    const merged = Object.assign({}, defaults, s, { chunkKiB });
    const toPersist = ver >= CHUNK_SETTING_VERSION
      ? null
      : { chunkKiB, chunkSettingVersion: CHUNK_SETTING_VERSION };
    return { merged, toPersist };
  }

  const api = { CHUNK_SETTING_VERSION, parseChunkKiB, resolveChunkSettings };
  root.LensingChunkSetting = api;
  if (typeof module !== "undefined" && module.exports) module.exports = api;
})(typeof globalThis !== "undefined" ? globalThis : this);
