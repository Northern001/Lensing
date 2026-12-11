#pragma once
#include <atomic>
#include <cstdint>
#include <functional>
#include <string>
#include <utility>
#include <vector>

#include "http_client.h"

namespace tg {

struct DownloadOptions {
    std::wstring url;
    std::string urlUtf8;
    std::wstring outputPath;   // empty -> derive from the response (CD/URL/CT)
    std::wstring outputDir;    // directory used when deriving a name
    int threads = 8;
    // When threadsMin > 0 and threadsMax >= threadsMin, the engine starts at
    // threadsMin and grows/shrinks the pool between the two bounds based on
    // measured throughput and error bursts (threads is ignored).
    int threadsMin = 0;
    int threadsMax = 0;
    uint64_t chunkSize = 0;  // bytes; 0 = auto (probe-based)
    int retries = 5;
    bool force = false;
    bool quiet = false;
    bool autoRename = false;   // on collision append " (n)" instead of failing
    uint64_t limitBytesPerSec = 0;  // aggregate speed cap, 0 = unlimited
    HeaderList extraHeaders;
    // FTP/FTPS login when the URL has no userinfo (CLI --user).
    std::wstring ftpUser, ftpPass;
    // Extra mirrors of the same file (same size, range-capable). Workers pick
    // sources by least in-flight requests and rotate away from failures.
    std::vector<std::wstring> mirrors;
    // Proxy for protocols WinHTTP cannot carry (FTP via curl): "host:port",
    // "http://host:port" or "socks5://[user:pass@]host:port". Empty = direct.
    std::wstring proxy;
    // Optional live feedback (background API mode). Called from worker threads.
    std::function<void(uint64_t done, uint64_t total)> onProgress;
    // Called once the output path is known (before writing), for persistence/UI.
    std::function<void(const std::wstring& output)> onOutput;
};

struct DownloadResult {
    bool ok = false;
    bool cancelled = false;
    int exitCode = 0;
    std::string error;
    std::string note;  // extra success note (e.g. DASH fallback without ffmpeg)
    uint64_t size = 0;
    double seconds = 0.0;
    std::string sha256Hex;
    std::wstring outputPath;  // resolved path (when known)
};

// Core engine: chunk scheduling, worker threads, resume state, verification.
class Downloader {
public:
    Downloader(HttpClient& http, DownloadOptions opt);
    ~Downloader();
    DownloadResult Run();

    // Ask an in-flight Run() to stop (used by the serve-mode cancel endpoint).
    void Cancel() { cancel_.store(true); }

private:
    HttpClient& http_;
    DownloadOptions opt_;
    std::atomic<bool> cancel_{false};
    std::wstring nameReservation_;  // auto-rename slot held while this task runs
};

void PrintLine(const std::string& line);  // line to stdout, flushed

// True once a Ctrl+C / Ctrl+Break was seen (serve mode uses it to shut down).
bool ShutdownRequested();

}  // namespace tg
