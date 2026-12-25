// PDF sniffing & naming helpers shared by background.js and popup.js.
// Pure functions only (UMD: globalThis.LensingPdfSniff in the extension, module.exports in Node tests).
(function (root, factory) {
  const api = factory();
  if (typeof module !== "undefined" && module.exports) module.exports = api;
  if (root) root.LensingPdfSniff = api;
})(typeof globalThis !== "undefined" ? globalThis : this, function () {
  "use strict";

  function pathnameOf(url) {
    try {
      return new URL(String(url || "")).pathname.toLowerCase();
    } catch (e) {
      return String(url || "").split(/[?#]/)[0].toLowerCase();
    }
  }

  function isHttpUrl(url) {
    return /^https?:\/\//i.test(String(url || ""));
  }

  function isPdfContentType(ct) {
    const base = String(ct || "").split(";")[0].trim().toLowerCase();
    return base === "application/pdf" || base === "application/x-pdf";
  }

  function isPdfUrl(url) {
    return isHttpUrl(url) && /\.pdf$/.test(pathnameOf(url));
  }

  // Decide whether an HTTP response is a PDF document we can download.
  // HTML login/error pages served at a .pdf URL are rejected by Content-Type;
  // non-2xx/3xx responses and non-http(s) schemes are rejected outright.
  function isPdfCapture(url, contentType, statusCode) {
    if (!isHttpUrl(url)) return false;
    if (typeof statusCode === "number" && statusCode > 0 && (statusCode < 200 || statusCode >= 400)) {
      return false;
    }
    if (isPdfContentType(contentType)) return true;
    const ctBase = String(contentType || "").split(";")[0].trim().toLowerCase();
    const ctNeutral = ctBase === "" || ctBase === "application/octet-stream" || ctBase === "binary/octet-stream";
    return /\.pdf$/.test(pathnameOf(url)) && ctNeutral;
  }

  function cleanPart(s) {
    return String(s || "")
      .replace(/[\\/:*?"<>|\x00-\x1f]+/g, " ")
      .replace(/\s+/g, " ")
      .trim()
      .replace(/^[.\s]+|[.\s]+$/g, "");
  }

  // Pick a safe *.pdf filename: keep a real .pdf basename from the URL when present,
  // otherwise fall back to the download attribute / link text / page title / URL tail.
  function pdfOutputName(url, title, downloadName) {
    let base = "";
    try {
      const raw = new URL(String(url || "")).pathname.split("/").pop() || "";
      base = decodeURIComponent(raw);
    } catch (e) {
      base = String(url || "").split(/[?#]/)[0].split("/").pop() || "";
    }
    const candidates = [];
    if (/\.pdf$/i.test(base)) candidates.push(base);
    candidates.push(downloadName, title, base, "download");
    let name = "";
    for (const c of candidates) {
      const cleaned = cleanPart(c);
      if (cleaned) {
        name = cleaned;
        break;
      }
    }
    while (/\.pdf$/i.test(name)) name = name.slice(0, -4).replace(/^[.\s]+|[.\s]+$/g, "");
    name = cleanPart(name).slice(0, 120).replace(/[.\s]+$/g, "");
    return (name || "download") + ".pdf";
  }

  // Whether an <a> element looks like a PDF download/view link without false positives
  // from tracking URLs that merely mention "a.pdf" inside their query string.
  function isPdfLinkCandidate(href, linkType, downloadName, text) {
    if (!isHttpUrl(href)) return false;
    if (/\.pdf$/.test(pathnameOf(href))) return true;
    if (isPdfContentType(linkType)) return true;
    const dl = String(downloadName || "").trim();
    if (/\.pdf$/i.test(dl)) return true;
    const t = String(text || "").trim();
    return t.length > 0 && t.length <= 120 && /\.pdf$/i.test(t);
  }

  function stripHash(u) {
    return String(u || "").split("#")[0];
  }

  function sameBaseUrl(a, b) {
    const sa = stripHash(a);
    const sb = stripHash(b);
    return !!sa && sa === sb;
  }

  return {
    isPdfContentType,
    isPdfUrl,
    isPdfCapture,
    pdfOutputName,
    isPdfLinkCandidate,
    sameBaseUrl,
    stripHash,
  };
});
