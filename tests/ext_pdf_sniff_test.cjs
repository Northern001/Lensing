// PDF sniffing, naming and handoff tests for the real Lensing browser extension.
// Runs in Node (no browser needed): loads pdf_sniff.js pure helpers and executes real background.js in a vm sandbox.
// Usage: node tests/ext_pdf_sniff_test.cjs

const fs = require("fs");
const path = require("path");
const vm = require("vm");

const EXT = path.join(__dirname, "..", "browser-extension");
let passed = 0;
let failed = 0;

function check(ok, label, info) {
  if (ok) {
    passed++;
    console.log("PASS " + label);
  } else {
    failed++;
    console.log("FAIL " + label + (info !== undefined ? "  [" + String(info) + "]" : ""));
  }
}

async function main() {
  let H = null;
  try {
    H = require(path.join(EXT, "pdf_sniff.js"));
  } catch (e) {
    check(false, "pdf_sniff.js loads in Node and exports LensingPdfSniff", e.message);
  }
  if (H) {
    check(!!H && typeof H.isPdfCapture === "function", "pdf_sniff.js exports pure helpers");
    // Content-type based PDF without .pdf in path (extensionless endpoints like /download?id=7)
    check(H.isPdfCapture("https://www.tup.com.cn/upload/books/yz/072298-01.pdf", "application/pdf", 200),
      "direct .pdf URL with application/pdf captured");
    check(H.isPdfCapture("https://example.test/download?id=7", "application/pdf; charset=binary", 200),
      "extensionless URL with Content-Type application/pdf captured");
    check(H.isPdfCapture("https://example.test/FILE.PDF?x=1", "application/octet-stream", 200),
      "uppercase .PDF path with octet-stream captured");
    // Guards against HTML login pages, errors and analytics query traps
    check(!H.isPdfCapture("https://example.test/secret.pdf", "text/html", 200),
      ".pdf URL returning HTML login page is NOT treated as PDF");
    check(!H.isPdfCapture("https://example.test/missing.pdf", "application/pdf", 404),
      "404 response is NOT captured as PDF");
    check(!H.isPdfCapture("https://example.test/track?file=a.pdf", "application/json", 200),
      ".pdf inside query string only is NOT captured");
    check(!H.isPdfCapture("file:///C:/a.pdf", "application/pdf", 200),
      "non-http(s) URL is NOT captured");

    const n1 = H.pdfOutputName("https://www.tup.com.cn/upload/books/yz/072298-01.pdf", "某教材书名", "");
    check(n1 === "072298-01.pdf", "pdfOutputName preserves real filename from .pdf URL", n1);
    const n2 = H.pdfOutputName("https://example.test/download?id=7", "第七章 样章 PDF", "");
    check(n2.endsWith(".pdf") && !n2.endsWith(".pdf.pdf") && n2.startsWith("第七章 样章"),
      "pdfOutputName falls back to link/title text with single .pdf suffix", n2);
    const n3 = H.pdfOutputName("https://example.test/view", "", 'a/b:c*d?e"f<g>h|i');
    check(n3.endsWith(".pdf") && !/[\\/:*?"<>|]/.test(n3), "pdfOutputName strips invalid filename characters", n3);

    check(H.isPdfLinkCandidate("https://www.tup.com.cn/upload/books/yz/072298-01.pdf", "", "", "") &&
      H.isPdfLinkCandidate("https://example.test/download?id=1", "application/pdf", "", "") &&
      H.isPdfLinkCandidate("https://example.test/get/123", "", "样章.pdf", "") &&
      !H.isPdfLinkCandidate("https://www.tup.com.cn/books/chapter/7.html", "text/html", "", "第7章") &&
      !H.isPdfLinkCandidate("https://www.tup.com.cn/track?f=a.pdf", "application/json", "", "track"),
      "isPdfLinkCandidate catches .pdf, type=application/pdf and download=.pdf without query false positives");

    check(H.sameBaseUrl("https://a.test/x.pdf#page=2", "https://a.test/x.pdf#page=3") &&
      !H.sameBaseUrl("https://a.test/x.pdf", "https://a.test/y.pdf"),
      "sameBaseUrl ignores #fragment changes but detects different document path");
  }

  // 2) Execute real background.js in a vm sandbox with filter-aware event registries.
  const store = {};
  const sessionStore = {};
  const cookies = [{ name: "pdf_sess", value: "ok123" }];
  const fetchedUrls = [];
  const bgListeners = [];
  const hdrListeners = [];
  const tabsUpdatedListeners = [];
  const runtimeMessageListeners = [];

  function regEvent(list) {
    return {
      addListener(fn, filter, extra) { list.push({ fn, filter: filter || {} }); },
      removeListener() {},
      hasListener() { return false; },
    };
  }

  const storageArea = (backing) => ({
    get(keys) {
      if (keys === null || keys === undefined) return Promise.resolve(Object.assign({}, backing));
      if (typeof keys === "string") return Promise.resolve(backing[keys] !== undefined ? { [keys]: backing[keys] } : {});
      if (Array.isArray(keys)) {
        const out = {};
        for (const k of keys) if (backing[k] !== undefined) out[k] = backing[k];
        return Promise.resolve(out);
      }
      if (typeof keys === "object") {
        const out = {};
        for (const k of Object.keys(keys)) out[k] = backing[k] !== undefined ? backing[k] : keys[k];
        return Promise.resolve(out);
      }
      return Promise.resolve({});
    },
    set(items) { Object.assign(backing, items || {}); return Promise.resolve(); },
    remove(keys) { for (const k of (Array.isArray(keys) ? keys : [keys])) delete backing[k]; return Promise.resolve(); },
  });

  const chromeObj = {
    storage: { sync: storageArea(store), session: storageArea(sessionStore) },
    cookies: { getAll: async () => cookies.map((c) => Object.assign({}, c)) },
    runtime: {
      onMessage: regEvent(runtimeMessageListeners),
      onInstalled: regEvent([]),
      onStartup: regEvent([]),
      getURL: (p) => "chrome-extension://testext/" + p,
      getManifest: () => ({ version: "test" }),
      id: "testext",
      lastError: null,
      sendMessage: () => Promise.resolve({}),
    },
    webRequest: {
      onBeforeSendHeaders: regEvent(bgListeners),
      onHeadersReceived: regEvent(hdrListeners),
      onCompleted: regEvent([]),
      onErrorOccurred: regEvent([]),
    },
    tabs: {
      onUpdated: regEvent(tabsUpdatedListeners),
      onRemoved: regEvent([]),
      onReplaced: regEvent([]),
      query: async () => [],
      create: async () => ({}),
    },
  };

  function makeGenericStub() {
    const fn = function () { return undefined; };
    return new Proxy(fn, {
      get(target, prop) {
        if (prop === "then") return undefined;
        if (prop === Symbol.toPrimitive) return () => "";
        return makeGenericStub();
      },
      apply() { return makeGenericStub(); },
      set() { return true; },
    });
  }
  const chromeProxy = new Proxy(chromeObj, {
    get(t, prop) {
      if (prop in t) return t[prop];
      return makeGenericStub();
    },
  });

  const fetchMock = async (url) => {
    fetchedUrls.push(String(url));
    return {
      ok: true,
      status: 200,
      json: async () => ({ ok: true, id: 321, version: "test" }),
      text: async () => JSON.stringify({ ok: true }),
      headers: { get: () => null },
    };
  };

  const sandbox = {
    console, URL, URLSearchParams, Promise, Object, Array, String, Number, Math, JSON,
    RegExp, Error, TypeError, Set, Map, Date, Number, parseInt, parseFloat, isFinite,
    setTimeout, clearTimeout, setInterval, clearInterval,
    chrome: chromeProxy,
    fetch: fetchMock,
    AbortController: global.AbortController,
    importScripts(file) {
      const code = fs.readFileSync(path.join(EXT, file), "utf8");
      vm.runInContext(code, ctx, { filename: file });
    },
  };
  sandbox.self = sandbox;
  sandbox.globalThis = sandbox;
  const ctx = vm.createContext(sandbox);

  try {
    const bgCode = fs.readFileSync(path.join(EXT, "background.js"), "utf8");
    vm.runInContext(bgCode, ctx, { filename: "background.js" });

    // Browser-like dispatch: only deliver to listeners subscribed for that request type.
    function dispatchBefore(d) {
      for (const l of bgListeners) {
        const types = l.filter && l.filter.types;
        if (!types || types.includes(d.type)) l.fn(d);
      }
    }
    function dispatchHeaders(d) {
      for (const l of hdrListeners) {
        const types = l.filter && l.filter.types;
        if (!types || types.includes(d.type)) l.fn(d);
      }
    }
    function fireHeadersRequest({ requestId, tabId, url, type, ct, len, range, status = 200 }) {
      dispatchBefore({
        requestId, tabId, url, type, method: "GET",
        requestHeaders: [
          { name: "Referer", value: "https://www.tup.com.cn/books/preview.html" },
          { name: "Cookie", value: "pdf_sess=ok123" },
          { name: "User-Agent", value: "TestUA/1.0" },
        ],
      });
      const rh = [{ name: "Content-Type", value: ct }];
      if (len) rh.push({ name: "Content-Length", value: String(len) });
      if (range) rh.push({ name: "Content-Range", value: range });
      dispatchHeaders({ requestId, tabId, url, type, statusCode: status, responseHeaders: rh });
    }
    function getCaptures(tabId) {
      return new Promise((resolve) => {
        const handler = runtimeMessageListeners[runtimeMessageListeners.length - 1].fn;
        handler({ type: "get-captures", tabId }, { tab: { id: tabId, url: "https://www.tup.com.cn/" } }, (r) => resolve(r || { ok: false, entries: [] }));
      });
    }

    const typesInfo = hdrListeners.map((l) => (l.filter && l.filter.types) || []).flat();
    check(typesInfo.includes("main_frame") && typesInfo.includes("sub_frame"),
      "background webRequest sniffer subscribes to main_frame (PDF viewer tabs) and sub_frame (iframe PDFs)",
      JSON.stringify(typesInfo));

    // Direct PDF opened in browser tab (main_frame)
    fireHeadersRequest({
      requestId: "pdf-main-1", tabId: 101, type: "main_frame",
      url: "https://www.tup.com.cn/upload/books/yz/072298-01.pdf",
      ct: "application/pdf", len: 4765843,
    });
    // iframe PDF (sub_frame) + extensionless PDF XHR (xmlhttprequest)
    fireHeadersRequest({
      requestId: "pdf-sub-1", tabId: 101, type: "sub_frame",
      url: "https://www.tup.com.cn/reader/sample.pdf", ct: "application/pdf", len: 204800,
    });
    fireHeadersRequest({
      requestId: "pdf-xhr-1", tabId: 101, type: "xmlhttprequest",
      url: "https://www.tup.com.cn/api/book/download?id=991", ct: "application/pdf",
      range: "bytes 0-1023/800000",
    });
    // Non-PDF decoys that must NOT appear
    fireHeadersRequest({
      requestId: "pdf-html-1", tabId: 101, type: "main_frame",
      url: "https://www.tup.com.cn/login/fake.pdf", ct: "text/html", len: 8192,
    });
    fireHeadersRequest({
      requestId: "pdf-404-1", tabId: 101, type: "xmlhttprequest",
      url: "https://www.tup.com.cn/missing.pdf", ct: "application/pdf", status: 404,
    });
    fireHeadersRequest({
      requestId: "pdf-query-1", tabId: 101, type: "xmlhttprequest",
      url: "https://www.tup.com.cn/track?u=072298-01.pdf", ct: "application/pdf", len: 120,
    });

    const cap = await getCaptures(101);
    const entries = (cap && cap.entries) || [];
    const pdfEntries = entries.filter((e) => e.kind === "pdf");
    const urls = entries.map((e) => e.url);
    check(pdfEntries.length === 3, "3 real PDF requests captured with kind='pdf'", JSON.stringify(entries.map((e) => [e.kind, e.url])));
    check(pdfEntries.some((e) => e.url.includes("072298-01.pdf") && e.size === 4765843 && e.cookie.includes("pdf_sess")),
      "direct main_frame PDF captured with Content-Length size and Cookie", JSON.stringify(pdfEntries.map((e) => [e.url, e.size])));
    check(pdfEntries.some((e) => e.url.includes("id=991") && e.size === 800000 && e.kind === "pdf"),
      "extensionless application/pdf XHR parsed size from Content-Range total");
    check(!urls.some((u) => u.includes("login/fake.pdf")) && !urls.some((u) => u.includes("missing.pdf")) && !urls.some((u) => u.includes("/track?")),
      "HTML login at .pdf path, 404 PDF and query-only .pdf are excluded", JSON.stringify(urls));

    // Fragment change in PDF viewer (#page=2) must NOT wipe captures; real navigation must clear
    const onUpdated = tabsUpdatedListeners[0] && tabsUpdatedListeners[0].fn;
    if (onUpdated) {
      onUpdated(101, { url: "https://www.tup.com.cn/upload/books/yz/072298-01.pdf#page=2" });
    }
    const afterFrag = await getCaptures(101);
    check(((afterFrag && afterFrag.entries) || []).length === 3,
      "PDF viewer #page=2 fragment change does not wipe sniffed PDF list", (afterFrag.entries || []).length);
    if (onUpdated) {
      onUpdated(101, { url: "https://www.tup.com.cn/books/other-page.html" });
    }
    const afterNav = await getCaptures(101);
    check(((afterNav && afterNav.entries) || []).length === 0,
      "navigating to a different base document clears old tab captures", (afterNav.entries || []).length);

    // Fragment wipe isolation on an ordinary captured resource
    fireHeadersRequest({
      requestId: "frag-mp4", tabId: 102, type: "xmlhttprequest",
      url: "https://cdn.test/video.mp4", ct: "video/mp4", len: 5000,
    });
    if (onUpdated) onUpdated(102, { url: "https://page.test/watch#t=120" });
    const fragMp4 = await getCaptures(102);
    check(((fragMp4 && fragMp4.entries) || []).some((e) => e.url.includes("video.mp4")),
      "same-document fragment update preserves already-captured media list", (fragMp4.entries || []).length);

    // pickBestMedia: PDF must not outrank a real video on a mixed page, but works as fallback on PDF-only page
    try {
      const pickFn = vm.runInContext("pickBestMedia", ctx);
      const mixed = pickFn([
        { url: "https://a.test/big.pdf", kind: "pdf", size: 20000000 },
        { url: "https://a.test/v.mp4", kind: "video", size: 1000000 },
      ]);
      const mixedPick = mixed && (mixed.single || mixed.video);
      check(!!mixedPick && mixedPick.url === "https://a.test/v.mp4",
        "floating pill prefers video over larger PDF on mixed pages", JSON.stringify(mixed));
      const pdfOnly = pickFn([{ url: "https://a.test/072298-01.pdf", kind: "pdf", size: 4765843 }]);
      const pdfPick = pdfOnly && (pdfOnly.single || pdfOnly.video);
      check(!!pdfPick && pdfPick.url === "https://a.test/072298-01.pdf",
        "floating pill can still pick a PDF on a PDF-only page", JSON.stringify(pdfOnly));
    } catch (e) {
      check(false, "pickBestMedia callable in background sandbox", e.message);
    }

    // sendDownload forwards options.output (PDF filename) and attaches browser cookies
    try {
      const sendFn = vm.runInContext("sendDownload", ctx);
      const before = fetchedUrls.length;
      await sendFn("https://www.tup.com.cn/api/book/download?id=991", {
        output: "072298-01.pdf",
        referer: "https://www.tup.com.cn/books/preview.html",
      });
      const apiCalls = fetchedUrls.slice(before).map((u) => new URL(u)).filter((u) => u.pathname.endsWith("/api/download"));
      check(apiCalls.length >= 1, "sendDownload reached /api/download", JSON.stringify(fetchedUrls.slice(before)));
      if (apiCalls.length) {
        const p = apiCalls[apiCalls.length - 1].searchParams;
        check(p.get("output") === "072298-01.pdf",
          "background sendDownload forwards PDF output filename to API", "output=" + p.get("output"));
        check((p.get("cookie") || "").includes("pdf_sess=ok123") &&
          [...p.getAll("header")].some((h) => /Referer:\s*https:\/\/www\.tup\.com\.cn/i.test(h)),
          "sendDownload carries browser cookie and Referer header for PDF download",
          "cookieLen=" + (p.get("cookie") || "").length);
      }
    } catch (e) {
      check(false, "background sendDownload with PDF options executes", e.message);
    }
  } catch (e) {
    check(false, "real background.js executes in PDF test sandbox", e && e.stack ? e.stack : e);
  }

  // 3) Execute real popup.js: scanPage() must surface visible PDF links/embeds,
  // and a direct PDF tab must be offered even when script injection is blocked.
  try {
    const els = {};
    const getEl = (id) => {
      if (!els[id]) {
        els[id] = {
          id, value: id === "threads" ? "8" : id === "chunk" ? "0" : "",
          textContent: "", innerHTML: "", className: "", hidden: false, disabled: false, checked: false,
          addEventListener() {}, classList: { add() {}, remove() {} },
          querySelectorAll() { return []; }, querySelector() { return null; },
        };
      }
      return els[id];
    };
    let capturedScanFn = null;
    let blockInjection = false;
    const pageBase = "https://www.tup.com.cn/booksCenter/book_07229801.html";
    const mkAnchor = (href, text, attrs = {}) => ({
      href, textContent: text,
      getAttribute(n) { return Object.prototype.hasOwnProperty.call(attrs, n) ? attrs[n] : null; },
    });
    const pageAnchors = [
      // Exact structure observed on https://www.tup.com.cn/booksCenter/book_07229801.html
      mkAnchor("https://www.tup.com.cn/upload/books/yz/072298-01.pdf", "样章下载"),
      mkAnchor("https://example.test/getSample?id=8", "第一章在线预览", { type: "application/pdf" }),
      mkAnchor("https://www.tup.com.cn/track?f=a.pdf", "track"),
      mkAnchor("https://www.tup.com.cn/booksCenter/", "图书中心"),
    ];
    const pageEmbeds = [
      {
        tagName: "EMBED",
        getAttribute(n) { return n === "src" ? "../upload/books/yz/072298-02.pdf" : ""; },
      },
    ];
    const fakePageDoc = {
      baseURI: pageBase,
      querySelectorAll(sel) {
        if (sel === "a[href]") return pageAnchors;
        if (sel === "embed[src], iframe[src], object[data]") return pageEmbeds;
        return [];
      },
    };
    const fakePerf = {
      getEntriesByType() {
        return [{ name: "https://www.tup.com.cn/static/app.js" }, { name: "https://cdn.test/xhr-loaded.pdf" }];
      },
    };

    const pChrome = {
      storage: { sync: storageArea({}), session: storageArea({}) },
      cookies: { getAll: async () => [] },
      runtime: {
        getManifest: () => ({ version: "test" }),
        sendMessage: async (m) => (m && m.type === "get-captures" ? { ok: true, entries: [] } : { ok: true, id: 1 }),
      },
      scripting: {
        executeScript: async (opts) => {
          if (blockInjection) throw new Error("Cannot access contents of url (PDF viewer)");
          if (opts && opts.func && opts.world === "MAIN" && String(opts.func).includes("performance.getEntriesByType")) {
            capturedScanFn = opts.func;
          }
          if (capturedScanFn && opts && opts.func === capturedScanFn) {
            const src = "(" + capturedScanFn.toString() + ")()";
            const res = vm.runInNewContext(src, { document: fakePageDoc, performance: fakePerf, URL, window: {} });
            return [{ result: res }];
          }
          return [{ result: [] }];
        },
      },
    };
    const pSandbox = {
      console, URL, URLSearchParams, Promise, Object, Array, String, Number, Math, JSON,
      RegExp, Error, Set, Map, Date, parseInt, parseFloat, isFinite, decodeURIComponent,
      setTimeout, clearTimeout, setInterval, clearInterval,
      chrome: pChrome,
      document: { getElementById: getEl, addEventListener() {}, hidden: false },
      navigator: { userAgent: "PopupTestUA/1.0" },
      fetch: async () => ({ ok: true, status: 200, json: async () => ({ version: "1.8.11", tasks: [] }) }),
    };
    pSandbox.window = pSandbox;
    pSandbox.globalThis = pSandbox;
    const pCtx = vm.createContext(pSandbox);
    for (const f of ["chunk_setting.js", "pdf_sniff.js", "popup.js"]) {
      vm.runInContext(fs.readFileSync(path.join(EXT, f), "utf8"), pCtx, { filename: f });
    }

    await vm.runInContext(
      '(async () => { tabInfo = { id: 201, url: ' + JSON.stringify(pageBase) + ', title: "图书详情" }; await scanPage(false); })()',
      pCtx
    );
    const found = vm.runInContext("mergedEntries()", pCtx);
    const pdfs = found.filter((e) => e.kind === "pdf");
    const names = pdfs.map((e) => vm.runInContext(`pdfNameFor(${JSON.stringify(e)})`, pCtx));

    check(capturedScanFn !== null, "popup scanPage passes self-contained scanFn to executeScript");
    check(pdfs.some((e) => e.url === "https://www.tup.com.cn/upload/books/yz/072298-01.pdf"),
      "popup page scan finds real TUP sample PDF anchor (/upload/books/yz/072298-01.pdf)", JSON.stringify(pdfs.map((e) => e.url)));
    check(pdfs.some((e) => e.url === "https://example.test/getSample?id=8") &&
      pdfs.some((e) => e.url === "https://www.tup.com.cn/upload/books/yz/072298-02.pdf") &&
      pdfs.some((e) => e.url === "https://cdn.test/xhr-loaded.pdf"),
      "popup page scan finds type=application/pdf link, relative <embed> PDF and resource-timing PDF");
    check(!found.some((e) => e.url.includes("/track?f=a.pdf")),
      "popup page scan ignores query-only .pdf tracking links");
    const idxMain = pdfs.findIndex((e) => e.url.includes("072298-01.pdf"));
    check(idxMain >= 0 && names[idxMain] === "072298-01.pdf" &&
      getEl("media").innerHTML.includes("072298-01.pdf") && getEl("media").innerHTML.includes(">PDF</span>"),
      "popup renders PDF badge and real filename for TUP PDF entry", getEl("media").innerHTML.slice(0, 200));

    // Built-in PDF viewer tab: script injection blocked -> still listed via tabInfo seed
    blockInjection = true;
    await vm.runInContext(
      '(async () => { tabInfo = { id: 202, url: "https://www.tup.com.cn/upload/books/yz/072298-01.pdf", title: "072298-01.pdf" }; captured = []; scanEntries = []; await scanPage(false); })()',
      pCtx
    );
    const viewerList = vm.runInContext("mergedEntries()", pCtx);
    check(viewerList.some((e) => e.kind === "pdf" && e.url === "https://www.tup.com.cn/upload/books/yz/072298-01.pdf") &&
      getEl("media").innerHTML.includes("072298-01.pdf"),
      "built-in PDF viewer tab (script injection blocked) still lists and renders the open PDF");

    // Direct send path from popup sets output + headers for PDF (batch & single click share this logic)
    const batchPdf = pdfs.find((e) => e.url.includes("072298-01.pdf"));
    const nameForBatch = vm.runInContext(`pdfNameFor(${JSON.stringify(batchPdf)})`, pCtx);
    check(nameForBatch === "072298-01.pdf" && !/[\\/:*?"<>|]/.test(nameForBatch),
      "popup PDF output name is safe single .pdf filename", nameForBatch);

    const apiHits = [];
    pSandbox.fetch = async (u) => {
      apiHits.push(String(u));
      return { ok: true, status: 200, json: async () => ({ ok: true, id: 77, tasks: [] }) };
    };
    const linkMsgs = [];
    pChrome.runtime.sendMessage = async (m) => {
      linkMsgs.push(m);
      return { ok: true, id: 88 };
    };
    await vm.runInContext(
      `(async () => {
        captured = [{ url: "https://example.test/getSample?id=8", kind: "pdf", cookie: "pdf_sess=ok123", referer: "https://example.test/books/1" }];
        scanEntries = [];
        mediaPicked.clear();
        renderMediaFromState();
        await sendCheckedMedia();
      })()`,
      pCtx
    );
    const dlCalls = apiHits.map((u) => new URL(u)).filter((u) => u.pathname.endsWith("/api/download"));
    const targetCall = dlCalls.find((u) => (u.searchParams.get("url") || "").includes("getSample?id=8"));
    const q0 = targetCall ? targetCall.searchParams : new URLSearchParams();
    const cookieSent = [...q0.getAll("header")].some((h) => /Cookie:\s*pdf_sess=ok123/i.test(h)) || (q0.get("cookie") || "").includes("pdf_sess=ok123");
    check(!!targetCall && (q0.get("output") || "").endsWith(".pdf") && cookieSent &&
      dlCalls.every((u) => (u.searchParams.get("output") || "").endsWith(".pdf")),
      "popup batch send for PDFs submits output=.pdf and session cookie for every PDF to /api/download",
      dlCalls.map((u) => u.toString()));

    await vm.runInContext(
      `(async () => {
        pageLinks = [{ url: "https://example.test/get/123", text: "第二章样章", download: "第二章样章.pdf", pdf: true, file: true }];
        renderLinks();
        document.getElementById("pagelinks").querySelectorAll = () => [{ checked: true, dataset: { i: "0" } }];
        await sendCheckedLinks();
      })()`,
      pCtx
    );
    const dlMsg = linkMsgs.find((m) => m && m.type === "download");
    check(!!dlMsg && dlMsg.options && dlMsg.options.output === "第二章样章.pdf",
      "popup page-link PDF send forwards Chinese .pdf output name via worker download message",
      JSON.stringify(dlMsg && dlMsg.options));
  } catch (e) {
    check(false, "real popup.js executes in PDF test sandbox", e && e.stack ? e.stack : e);
  }

  console.log(`\next PDF sniff test: ${passed} passed, ${failed} failed`);
  if (failed > 0) process.exit(1);
}

main().catch((e) => {
  console.error("uncaught test error:", e && e.stack ? e.stack : e);
  process.exit(1);
});
