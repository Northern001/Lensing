#pragma once
#include <cstdint>
#include <string>

#include "http_client.h"

namespace tg {

struct DownloadOptions {
    std::wstring url;
    std::string urlUtf8;
    std::wstring outputPath;
    int threads = 8;
    uint64_t chunkSize = 1024 * 1024;  // bytes
    int retries = 5;
    bool force = false;
    bool quiet = false;
};

struct DownloadResult {
    bool ok = false;
    bool cancelled = false;
    int exitCode = 0;
    std::string error;
    uint64_t size = 0;
    double seconds = 0.0;
    std::string sha256Hex;
};

// Core engine: chunk scheduling, worker threads, resume state, verification.
class Downloader {
public:
    Downloader(HttpClient& http, DownloadOptions opt);
    DownloadResult Run();

private:
    HttpClient& http_;
    DownloadOptions opt_;
};

void PrintLine(const std::string& line);  // line to stdout, flushed

}  // namespace tg
