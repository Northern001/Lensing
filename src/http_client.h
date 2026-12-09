#pragma once
#include <atomic>
#include <cstdint>
#include <functional>
#include <string>
#include <utility>
#include <vector>

namespace tg {

using HeaderList = std::vector<std::pair<std::string, std::string>>;

struct ProbeResult {
    bool ok = false;
    bool rangeSupported = false;  // server honours "Range: bytes=a-b" with 206
    bool hasSize = false;         // Content-Length / Content-Range total known
    uint64_t size = 0;
    int statusCode = 0;
    std::wstring finalUrl;        // URL after redirects
    std::wstring contentDisposition;
    std::wstring contentType;
    std::string error;
};

// Thin HTTP client built on WinHTTP (Windows built-in, HTTPS via Schannel,
// follows redirects). One shared session; every call creates its own
// connection/request handles, so it is safe to use from multiple threads.
class HttpClient {
public:
    HttpClient();
    ~HttpClient();
    HttpClient(const HttpClient&) = delete;
    HttpClient& operator=(const HttpClient&) = delete;

    bool Init(std::string& err);

    // Determine range support and total size without downloading the body.
    ProbeResult Probe(const std::wstring& url, const HeaderList& extra = {});

    // Download the inclusive byte range [start, end]. The sink is called with
    // consecutive data blocks; it must consume everything immediately.
    // Returns true only if exactly end-start+1 bytes were delivered.
    bool FetchRange(const std::wstring& url, uint64_t start, uint64_t end,
                    const std::function<bool(const char*, size_t)>& sink,
                    const std::atomic<bool>& cancel, std::string& err,
                    const HeaderList& extra = {}, int* retryAfterSeconds = nullptr);

    // Download the whole body (no Range header), streaming sequentially.
    bool FetchStream(const std::wstring& url,
                     const std::function<bool(const char*, size_t)>& sink,
                     const std::atomic<bool>& cancel, std::string& err,
                     const HeaderList& extra = {});

private:
    struct Impl;
    Impl* impl_;
};

}  // namespace tg
