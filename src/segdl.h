#pragma once
#include <atomic>
#include <cstdint>
#include <functional>
#include <string>
#include <vector>

#include "downloader.h"
#include "http_client.h"

namespace tg {

// One media segment of an HLS playlist or a DASH representation.
// `iv`/`encrypted` are opaque fields for the caller's fetch callback (HLS
// AES-128); the engine only carries them through.
struct SegmentSpec {
    std::string url;
    bool hasRange = false;
    uint64_t offset = 0;
    uint64_t length = 0;
    std::vector<unsigned char> iv;
    bool encrypted = false;
};

struct SegmentSetOptions {
    std::wstring finalPath;   // assembled output (written via .tmp + rename)
    std::string fingerprint;  // plan identity; a mismatch discards old progress
    int concurrency = 4;      // worker threads (clamped to 1..16, <= segments)
    int retries = 5;          // extra attempts per segment
    SegmentSpec init;         // optional EXT-X-MAP / DASH initialization (url empty = none)
    std::vector<SegmentSpec> segments;
    uint64_t estimate = 0;    // expected total bytes (0 = unknown/adaptive)
};

struct SegmentSetResult {
    bool ok = false;
    bool cancelled = false;
    std::string error;
    uint64_t bytes = 0;
    size_t resumedSegments = 0;
    size_t totalSegments = 0;
};

// Downloads a segment list concurrently with resume support:
//  * completed segments live in "<finalPath>.parts/seg_NNNNN.bin" (temp+rename,
//    so a file only exists when complete) plus an optional init.bin;
//  * the parts directory holds a state fingerprint; when the plan changes the
//    old parts are discarded and the download starts over;
//  * on cancel/error the parts are kept, and the next run skips them;
//  * on success the files are concatenated in order into "<finalPath>.tmp"
//    and renamed to finalPath, then the parts directory is removed.
// `fetch` must download (and decrypt) exactly one segment into memory.
bool DownloadSegmentSet(
    HttpClient& http, const DownloadOptions& opt, const SegmentSetOptions& set,
    std::atomic<bool>& cancel,
    const std::function<bool(const SegmentSpec&, std::vector<unsigned char>&,
                             std::string&)>& fetch,
    SegmentSetResult& result);

// Output-name resolution shared by the segment downloaders (HLS/DASH): honours
// opt.outputPath, derives "<url stem><defaultExt>" otherwise, applies auto
// rename on collision and keeps a process-wide reservation while running.
// Returns false and fills exitCode/err on conflict.
bool ResolveMediaOutput(const DownloadOptions& opt, const std::wstring& defaultExt,
                        std::wstring& out, std::wstring& reservation, int& exitCode,
                        std::string& err);
void ReleaseMediaOutput(const std::wstring& key);

}  // namespace tg
