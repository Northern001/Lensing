#pragma once

#include <atomic>
#include <cstdint>
#include <functional>
#include <string>
#include <vector>

#include "downloader.h"  // tg::HeaderList

namespace tg {

// `turboget grab <url> [options]`: crawl a static site (same host by default,
// bounded depth/page/file counts), collect downloadable files matching the
// extension and size filters, and mirror them under <dir>/<host>/<url path>.
struct GrabOptions {
    std::string url;
    std::wstring dir;
    int depth = 1;
    int maxPages = 100;
    int maxFiles = 200;
    int threads = 8;
    int retries = 5;
    uint64_t limitBps = 0;
    uint64_t minSize = 0;
    uint64_t maxSize = 0;
    bool anyHost = false;
    bool force = false;
    bool quiet = false;
    std::wstring proxy;
    std::wstring authUser, authPass;
    HeaderList headers;
    std::vector<std::string> accept;  // lower-case extensions; "*" = any
    std::vector<std::string> reject;
};

// Live progress for the GUI. The CLI leaves these empty and relies on the
// printed lines instead; the engine always calls them when provided.
struct GrabObserver {
    // Crawl phase: pages fetched so far, files found so far, latest page URL.
    std::function<void(int pages, int files, const std::string& url)> onCrawl;
    // Crawl finished: page and file totals.
    std::function<void(int pages, int files)> onCrawlDone;
    // One file starts downloading (index is 1-based, total is the crawl result).
    std::function<void(int index, int total, const std::string& url,
                       const std::wstring& path)> onFileStart;
    // Cumulative bytes downloaded across all files so far.
    std::function<void(uint64_t bytes)> onBytes;
    // A file attempt finished; `error` is filled when it failed.
    std::function<void(bool ok, const std::string& error)> onFileDone;
};

struct GrabSummary {
    int pages = 0;
    int found = 0;
    int saved = 0;
    int skippedExisting = 0;
    int skipped = 0;
    int failed = 0;
    bool cancelled = false;
};

// Runs a grab. `cancel` is polled between pages/files and also cancels the
// active download within ~100 ms. Returns 0 when the crawl ran (per-file
// failures are counted in `summary.failed`), 1 when HTTP init failed, 2 when
// the start URL is invalid. `error` explains non-zero start failures.
int RunGrab(GrabOptions options, const std::atomic<bool>& cancel,
            const GrabObserver& observer, GrabSummary& summary, std::string& error);

// "50M" / "800K" / "2G" -> bytes (plain numbers are bytes; 0 = unlimited).
uint64_t ParseSizeText(const std::wstring& text);

// "pdf, .docx; zip" -> {"pdf","docx","zip"} (lower-case, leading dots removed).
std::vector<std::string> ParseExtList(const std::wstring& text);

// <dir>/<host:port with ':' replaced> — the per-site mirror root.
std::wstring GrabDestinationRoot(const std::string& url, const std::wstring& dir);

int RunGrabCli(int argc, wchar_t** argv);

}  // namespace tg
