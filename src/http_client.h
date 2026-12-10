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
    // Validators used to make resuming safe (If-Range / change detection).
    std::wstring etag;          // raw ETag header, empty when absent
    std::wstring lastModified;  // raw Last-Modified header
    std::wstring httpProtocol;  // "HTTP/2" or "HTTP/1.1" (negotiated)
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

    // proxy: empty = WinHTTP default (system proxy). Otherwise "host:port",
    // optionally with a scheme prefix ("http://host:port").
    bool Init(std::string& err, const std::wstring& proxy = L"");

    // Basic/Digest/NTLM credentials, applied when a server answers 401.
    // The scheme is picked from the WWW-Authenticate challenge (one retry).
    void SetAuth(const std::wstring& user, const std::wstring& pass);

    // Determine range support and total size without downloading the body.
    ProbeResult Probe(const std::wstring& url, const HeaderList& extra = {});

    // Download the inclusive byte range [start, end]. The sink is called with
    // consecutive data blocks; it must consume everything immediately.
    // Returns true only if exactly end-start+1 bytes were delivered.
    // ifRange: when non-empty, an "If-Range" header is sent; a plain 200 means
    // the resource changed and the caller must restart (no silent mixing).
    bool FetchRange(const std::wstring& url, uint64_t start, uint64_t end,
                    const std::function<bool(const char*, size_t)>& sink,
                    const std::atomic<bool>& cancel, std::string& err,
                    const HeaderList& extra = {}, int* retryAfterSeconds = nullptr,
                    const std::wstring& ifRange = L"");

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
