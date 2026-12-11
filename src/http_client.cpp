#include "http_client.h"

#include <windows.h>
#include <winhttp.h>

#include <cstdio>
#include <cstring>
#include <cwchar>
#include <cwctype>
#include <memory>
#include <utility>
#include <vector>

#include "socks_bridge.h"
#include "util.h"
#include "version.h"

#ifndef WINHTTP_OPTION_REDIRECT_POLICY
#define WINHTTP_OPTION_REDIRECT_POLICY 88
#define WINHTTP_OPTION_REDIRECT_POLICY_ALWAYS 2
#endif
#ifndef WINHTTP_OPTION_ENABLE_HTTP_PROTOCOL
#define WINHTTP_OPTION_ENABLE_HTTP_PROTOCOL 84
#endif
#ifndef WINHTTP_OPTION_HTTP_PROTOCOL_USED
#define WINHTTP_OPTION_HTTP_PROTOCOL_USED 89
#endif
#ifndef WINHTTP_PROTOCOL_FLAG_HTTP2
#define WINHTTP_PROTOCOL_FLAG_HTTP2 0x1
#endif

namespace tg {

namespace {

std::string WinErr(const char* what) {
    DWORD e = GetLastError();
    char buf[96];
    snprintf(buf, sizeof(buf), " (win32 error %lu)", (unsigned long)e);
    return std::string(what) + buf;
}

struct UrlParts {
    std::wstring host;
    std::wstring object;  // path + query
    INTERNET_PORT port = 0;
    bool https = false;
};

bool CrackUrl(const std::wstring& url, UrlParts& out, std::string& err) {
    URL_COMPONENTS uc{};
    uc.dwStructSize = sizeof(uc);
    uc.dwSchemeLength = (DWORD)-1;
    uc.dwHostNameLength = (DWORD)-1;
    uc.dwUrlPathLength = (DWORD)-1;
    uc.dwExtraInfoLength = (DWORD)-1;
    if (!WinHttpCrackUrl(url.c_str(), (DWORD)url.size(), 0, &uc)) {
        err = "invalid URL (expected http:// or https://...)";
        return false;
    }
    if (uc.dwHostNameLength == 0) {
        err = "URL has no host";
        return false;
    }
    out.host.assign(uc.lpszHostName, uc.dwHostNameLength);
    out.port = uc.nPort;
    out.https = (uc.nScheme == INTERNET_SCHEME_HTTPS);
    std::wstring path(uc.lpszUrlPath, uc.dwUrlPathLength);
    std::wstring extra = uc.lpszExtraInfo ? std::wstring(uc.lpszExtraInfo, uc.dwExtraInfoLength) : L"";
    out.object = path + extra;
    if (out.object.empty()) out.object = L"/";
    return true;
}

struct Request {
    HINTERNET connect = nullptr;
    HINTERNET request = nullptr;
    ~Request() {
        if (request) WinHttpCloseHandle(request);
        if (connect) WinHttpCloseHandle(connect);
    }
};

bool QueryHeaderStr(HINTERNET request, DWORD query, std::wstring& out) {
    DWORD len = 0;
    WinHttpQueryHeaders(request, query, WINHTTP_HEADER_NAME_BY_INDEX, WINHTTP_NO_OUTPUT_BUFFER, &len,
                        WINHTTP_NO_HEADER_INDEX);
    if (GetLastError() != ERROR_INSUFFICIENT_BUFFER || len < sizeof(wchar_t)) return false;
    std::wstring buf(len / sizeof(wchar_t), L'\0');
    if (!WinHttpQueryHeaders(request, query, WINHTTP_HEADER_NAME_BY_INDEX, buf.data(), &len,
                             WINHTTP_NO_HEADER_INDEX))
        return false;
    buf.resize(len / sizeof(wchar_t));
    while (!buf.empty() && buf.back() == L'\0') buf.pop_back();
    out = std::move(buf);
    return true;
}

// Query a header by name (ETag, Last-Modified, ...); returns false if absent.
bool QueryHeaderNamed(HINTERNET request, const wchar_t* name, std::wstring& out) {
    DWORD len = 0;
    WinHttpQueryHeaders(request, WINHTTP_QUERY_CUSTOM, name, WINHTTP_NO_OUTPUT_BUFFER, &len,
                        WINHTTP_NO_HEADER_INDEX);
    if (GetLastError() != ERROR_INSUFFICIENT_BUFFER || len < sizeof(wchar_t)) return false;
    std::wstring buf(len / sizeof(wchar_t), L'\0');
    if (!WinHttpQueryHeaders(request, WINHTTP_QUERY_CUSTOM, name, buf.data(), &len,
                             WINHTTP_NO_HEADER_INDEX))
        return false;
    buf.resize(len / sizeof(wchar_t));
    while (!buf.empty() && buf.back() == L'\0') buf.pop_back();
    out = std::move(buf);
    return true;
}

const wchar_t* SchemeFromChallenge(const std::wstring& challenge) {
    // The challenge looks like `Basic realm="..."` or `NTLM`, possibly
    // repeated for several schemes. Take the first scheme token offered.
    std::wstring up;
    up.reserve(challenge.size());
    for (wchar_t c : challenge) up.push_back((wchar_t)std::towupper(c));
    auto starts = [&](const wchar_t* p) { return up.rfind(p, 0) == 0; };
    if (starts(L"BASIC")) return L"basic";
    if (starts(L"DIGEST")) return L"digest";
    if (starts(L"NTLM")) return L"ntlm";
    if (starts(L"NEGOTIATE")) return L"negotiate";
    return nullptr;
}

bool OpenGet(HINTERNET session, const UrlParts& u,
             const std::vector<std::pair<std::wstring, std::wstring>>& headers, Request& r,
             DWORD& status, std::string& err, const std::wstring& authUser,
             const std::wstring& authPass) {
    r.connect = WinHttpConnect(session, u.host.c_str(), u.port, 0);
    if (!r.connect) {
        err = WinErr("WinHttpConnect failed");
        return false;
    }
    r.request = WinHttpOpenRequest(r.connect, L"GET", u.object.c_str(), nullptr, WINHTTP_NO_REFERER,
                                   WINHTTP_DEFAULT_ACCEPT_TYPES, u.https ? WINHTTP_FLAG_SECURE : 0);
    if (!r.request) {
        err = WinErr("WinHttpOpenRequest failed");
        return false;
    }
    DWORD policy = WINHTTP_OPTION_REDIRECT_POLICY_ALWAYS;
    WinHttpSetOption(r.request, WINHTTP_OPTION_REDIRECT_POLICY, &policy, sizeof(policy));
    // Ask for HTTP/2; servers that only speak HTTP/1.1 simply ignore this.
    DWORD proto = WINHTTP_PROTOCOL_FLAG_HTTP2;
    WinHttpSetOption(r.request, WINHTTP_OPTION_ENABLE_HTTP_PROTOCOL, &proto, sizeof(proto));

    for (const auto& h : headers) {
        std::wstring line = h.first + L": " + h.second;
        if (!WinHttpAddRequestHeaders(r.request, line.c_str(), (DWORD)-1,
                                      WINHTTP_ADDREQ_FLAG_ADD | WINHTTP_ADDREQ_FLAG_REPLACE)) {
            err = WinErr("WinHttpAddRequestHeaders failed");
            return false;
        }
    }
    if (!WinHttpSendRequest(r.request, WINHTTP_NO_ADDITIONAL_HEADERS, 0, WINHTTP_NO_REQUEST_DATA, 0, 0,
                            0)) {
        err = WinErr("WinHttpSendRequest failed");
        return false;
    }
    if (!WinHttpReceiveResponse(r.request, nullptr)) {
        err = WinErr("WinHttpReceiveResponse failed");
        return false;
    }
    DWORD len = sizeof(status);
    if (!WinHttpQueryHeaders(r.request, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER,
                             WINHTTP_HEADER_NAME_BY_INDEX, &status, &len, WINHTTP_NO_HEADER_INDEX)) {
        err = WinErr("querying status code failed");
        return false;
    }

    // Basic / Digest / NTLM: on a 401 challenge, attach the supplied
    // credentials using the offered scheme and replay the request once.
    if (status == 401 && !authUser.empty()) {
        std::wstring challenge;
        if (QueryHeaderStr(r.request, WINHTTP_QUERY_WWW_AUTHENTICATE, challenge)) {
            const wchar_t* scheme = SchemeFromChallenge(challenge);
            DWORD authScheme = 0;
            if (scheme && wcscmp(scheme, L"basic") == 0) authScheme = WINHTTP_AUTH_SCHEME_BASIC;
            else if (scheme && wcscmp(scheme, L"digest") == 0) authScheme = WINHTTP_AUTH_SCHEME_DIGEST;
            else if (scheme && wcscmp(scheme, L"ntlm") == 0) authScheme = WINHTTP_AUTH_SCHEME_NTLM;
            else if (scheme && wcscmp(scheme, L"negotiate") == 0)
                authScheme = WINHTTP_AUTH_SCHEME_NEGOTIATE;
            if (authScheme &&
                WinHttpSetCredentials(r.request, WINHTTP_AUTH_TARGET_SERVER, authScheme,
                                      authUser.c_str(), authPass.c_str(), nullptr)) {
                if (WinHttpSendRequest(r.request, WINHTTP_NO_ADDITIONAL_HEADERS, 0,
                                       WINHTTP_NO_REQUEST_DATA, 0, 0, 0) &&
                    WinHttpReceiveResponse(r.request, nullptr)) {
                    len = sizeof(status);
                    WinHttpQueryHeaders(r.request,
                                        WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER,
                                        WINHTTP_HEADER_NAME_BY_INDEX, &status, &len,
                                        WINHTTP_NO_HEADER_INDEX);
                }
            }
        }
    }
    return true;
}

// Parse "bytes START-END/TOTAL" or "bytes */TOTAL". Returns false on garbage.
bool ParseContentRange(const std::string& raw, uint64_t& start, uint64_t& end, uint64_t& total,
                       bool& hasTotal) {
    std::string s = raw;
    while (!s.empty() && (s.back() == '\r' || s.back() == '\n' || s.back() == ' ')) s.pop_back();
    if (s.rfind("bytes ", 0) != 0) return false;
    s = s.substr(6);
    size_t slash = s.find('/');
    if (slash == std::string::npos) return false;
    std::string range = s.substr(0, slash);
    std::string tot = s.substr(slash + 1);
    hasTotal = false;
    if (tot != "*") {
        if (!util::ParseU64(tot, total)) return false;
        hasTotal = true;
    }
    if (range == "*") return true;
    size_t dash = range.find('-');
    if (dash == std::string::npos) return false;
    return util::ParseU64(range.substr(0, dash), start) &&
           util::ParseU64(range.substr(dash + 1), end);
}

// Read (and discard) a small response body so the connection is returned to
// the pool in a clean state. Used for the 1-byte probe response.
void DrainSmallBody(HINTERNET request, uint64_t cap) {
    char buf[16384];
    uint64_t total = 0;
    while (total < cap) {
        DWORD read = 0;
        if (!WinHttpReadData(request, buf, (DWORD)sizeof(buf), &read) || read == 0) return;
        total += read;
    }
}

// Append caller-provided headers (e.g. Referer/Cookie/User-Agent) to the
// wide-character header list. CR/LF is rejected to avoid header injection.
void AppendExtra(std::vector<std::pair<std::wstring, std::wstring>>& headers,
                 const HeaderList& extra) {
    for (const auto& h : extra) {
        if (h.first.empty()) continue;
        if (h.first.find_first_of("\r\n") != std::string::npos ||
            h.second.find_first_of("\r\n") != std::string::npos)
            continue;
        headers.emplace_back(util::U82W(h.first), util::U82W(h.second));
    }
}

}  // namespace

struct HttpClient::Impl {
    HINTERNET session = nullptr;
    std::wstring authUser;
    std::wstring authPass;
    std::unique_ptr<SocksBridge> socks;
};

void HttpClient::SetAuth(const std::wstring& user, const std::wstring& pass) {
    impl_->authUser = user;
    impl_->authPass = pass;
}

HttpClient::HttpClient() : impl_(new Impl()) {}

HttpClient::~HttpClient() {
    if (impl_->session) WinHttpCloseHandle(impl_->session);
    delete impl_;
}

bool HttpClient::Init(std::string& err, const std::wstring& proxy) {
    const std::wstring userAgent = L"TurboGet/" + util::U82W(tg::kVersion);
    std::wstring proxyName = proxy;
    // SOCKS5 is not a WinHTTP proxy type: start a loopback CONNECT bridge and
    // let WinHTTP treat it as an ordinary HTTP proxy.
    auto usesSocks = [](const std::wstring& s) {
        return _wcsnicmp(s.c_str(), L"socks5://", 9) == 0 ||
               _wcsnicmp(s.c_str(), L"socks5h://", 10) == 0;
    };
    if (usesSocks(proxyName)) {
        impl_->socks.reset(new SocksBridge());
        std::string serr;
        if (!impl_->socks->Start(proxyName, serr)) {
            err = serr;
            impl_->socks.reset();
            return false;
        }
        proxyName = impl_->socks->LocalAddress();
    } else {
        // Accept "http://host:port" as a convenience; WinHTTP wants "host:port".
        auto stripScheme = [](std::wstring& s, const wchar_t* scheme) {
            size_t n = wcslen(scheme);
            if (s.size() >= n && _wcsnicmp(s.c_str(), scheme, n) == 0) s = s.substr(n);
        };
        stripScheme(proxyName, L"http://");
        stripScheme(proxyName, L"https://");
    }
    const DWORD access =
        proxyName.empty() ? WINHTTP_ACCESS_TYPE_DEFAULT_PROXY : WINHTTP_ACCESS_TYPE_NAMED_PROXY;
    const wchar_t* name = proxyName.empty() ? WINHTTP_NO_PROXY_NAME : proxyName.c_str();
    impl_->session = WinHttpOpen(userAgent.c_str(), access, name, WINHTTP_NO_PROXY_BYPASS, 0);
    if (!impl_->session) {
        err = WinErr("WinHttpOpen failed");
        return false;
    }
    WinHttpSetTimeouts(impl_->session, 15000, 15000, 15000, 60000);
    return true;
}

ProbeResult HttpClient::Probe(const std::wstring& url, const HeaderList& extra) {
    ProbeResult r;
    UrlParts u;
    if (!CrackUrl(url, u, r.error)) return r;

    Request req;
    DWORD status = 0;
    std::vector<std::pair<std::wstring, std::wstring>> headers = {
        {L"Range", L"bytes=0-0"},
        {L"Accept-Encoding", L"identity"},
    };
    AppendExtra(headers, extra);
    if (!OpenGet(impl_->session, u, headers, req, status, r.error, impl_->authUser,
                 impl_->authPass))
        return r;
    r.statusCode = (int)status;
    if (status == 206) DrainSmallBody(req.request, 64 * 1024);

    // Metadata used for naming the output file.
    {
        DWORD len = 0;
        WinHttpQueryOption(req.request, WINHTTP_OPTION_URL, nullptr, &len);
        if (GetLastError() == ERROR_INSUFFICIENT_BUFFER && len > sizeof(wchar_t)) {
            std::wstring finalUrl(len / sizeof(wchar_t), L'\0');
            if (WinHttpQueryOption(req.request, WINHTTP_OPTION_URL, finalUrl.data(), &len)) {
                finalUrl.resize(len / sizeof(wchar_t));
                while (!finalUrl.empty() && finalUrl.back() == L'\0') finalUrl.pop_back();
                r.finalUrl = std::move(finalUrl);
            }
        }
    }
    QueryHeaderStr(req.request, WINHTTP_QUERY_CONTENT_DISPOSITION, r.contentDisposition);
    QueryHeaderStr(req.request, WINHTTP_QUERY_CONTENT_TYPE, r.contentType);
    QueryHeaderNamed(req.request, L"ETag", r.etag);
    QueryHeaderNamed(req.request, L"Last-Modified", r.lastModified);
    {
        DWORD used = 0, usedLen = sizeof(used);
        if (WinHttpQueryOption(req.request, WINHTTP_OPTION_HTTP_PROTOCOL_USED, &used, &usedLen) &&
            usedLen == sizeof(used)) {
            r.httpProtocol = (used & WINHTTP_PROTOCOL_FLAG_HTTP2) ? L"HTTP/2" : L"HTTP/1.1";
        }
    }

    if (status == 206) {
        std::wstring cr;
        if (QueryHeaderStr(req.request, WINHTTP_QUERY_CONTENT_RANGE, cr)) {
            uint64_t a = 0, b = 0, total = 0;
            bool hasTotal = false;
            if (ParseContentRange(util::W2U8(cr), a, b, total, hasTotal) && hasTotal) {
                r.ok = true;
                r.rangeSupported = true;
                r.hasSize = true;
                r.size = total;
                return r;
            }
        }
        r.ok = true;  // weird 206 without usable Content-Range: stream fallback
        r.rangeSupported = false;
        r.hasSize = false;
        return r;
    }
    if (status == 200) {
        r.ok = true;
        r.rangeSupported = false;
        std::wstring cl;
        uint64_t len = 0;
        if (QueryHeaderStr(req.request, WINHTTP_QUERY_CONTENT_LENGTH, cl) &&
            util::ParseU64(util::W2U8(cl), len)) {
            r.hasSize = true;
            r.size = len;
        }
        return r;
    }
    if (status == 416) {
        std::wstring cr;
        if (QueryHeaderStr(req.request, WINHTTP_QUERY_CONTENT_RANGE, cr)) {
            uint64_t a = 0, b = 0, total = 0;
            bool hasTotal = false;
            if (ParseContentRange(util::W2U8(cr), a, b, total, hasTotal) && hasTotal && total == 0) {
                r.ok = true;
                r.rangeSupported = true;
                r.hasSize = true;
                r.size = 0;
                return r;
            }
        }
        r.error = "HTTP 416 (range not satisfiable)";
        return r;
    }
    r.error = "HTTP " + std::to_string(status);
    return r;
}

bool HttpClient::FetchRange(const std::wstring& url, uint64_t start, uint64_t end,
                            const std::function<bool(const char*, size_t)>& sink,
                            const std::atomic<bool>& cancel, std::string& err,
                            const HeaderList& extra, int* retryAfterSeconds,
                            const std::wstring& ifRange) {
    if (retryAfterSeconds) *retryAfterSeconds = 0;
    UrlParts u;
    if (!CrackUrl(url, u, err)) return false;

    Request req;
    DWORD status = 0;
    std::wstring range = L"bytes=" + std::to_wstring(start) + L"-" + std::to_wstring(end);
    std::vector<std::pair<std::wstring, std::wstring>> headers = {
        {L"Range", range},
        {L"Accept-Encoding", L"identity"},
    };
    if (!ifRange.empty()) headers.emplace_back(L"If-Range", ifRange);
    AppendExtra(headers, extra);
    if (!OpenGet(impl_->session, u, headers, req, status, err, impl_->authUser,
                 impl_->authPass))
        return false;
    if (status == 429 && retryAfterSeconds) {
        std::wstring ra;
        if (QueryHeaderStr(req.request, WINHTTP_QUERY_RETRY_AFTER, ra))
            *retryAfterSeconds = atoi(util::W2U8(ra).c_str());
    }
    if (status != 206) {
        if (!ifRange.empty() && status == 200) {
            // If-Range did not match: the server sent the whole (new) body.
            err = "remote file changed on the server (use --force to restart)";
            return false;
        }
        err = "server returned HTTP " + std::to_string(status) + " instead of 206 for a range request";
        return false;
    }
    std::wstring cr;
    if (!QueryHeaderStr(req.request, WINHTTP_QUERY_CONTENT_RANGE, cr)) {
        err = "missing Content-Range in 206 response";
        return false;
    }
    uint64_t a = 0, b = 0, total = 0;
    bool hasTotal = false;
    if (!ParseContentRange(util::W2U8(cr), a, b, total, hasTotal) || a != start || b != end) {
        err = "unexpected Content-Range: " + util::W2U8(cr);
        return false;
    }

    const uint64_t expected = end - start + 1;
    uint64_t got = 0;
    std::vector<char> buf(256 * 1024);
    for (;;) {
        if (cancel.load()) {
            err = "interrupted";
            return false;
        }
        DWORD read = 0;
        if (!WinHttpReadData(req.request, buf.data(), (DWORD)buf.size(), &read)) {
            err = WinErr("WinHttpReadData failed");
            return false;
        }
        if (read == 0) break;
        if (!sink(buf.data(), (size_t)read)) {
            err = "local write failed";
            return false;
        }
        got += read;
    }
    if (got != expected) {
        err = "short read (" + std::to_string(got) + " of " + std::to_string(expected) + " bytes)";
        return false;
    }
    return true;
}

bool HttpClient::FetchStream(const std::wstring& url,
                             const std::function<bool(const char*, size_t)>& sink,
                             const std::atomic<bool>& cancel, std::string& err,
                             const HeaderList& extra) {
    UrlParts u;
    if (!CrackUrl(url, u, err)) return false;

    Request req;
    DWORD status = 0;
    std::vector<std::pair<std::wstring, std::wstring>> headers = {
        {L"Accept-Encoding", L"identity"},
    };
    AppendExtra(headers, extra);
    if (!OpenGet(impl_->session, u, headers, req, status, err, impl_->authUser,
                 impl_->authPass))
        return false;
    if (status >= 400) {
        err = "HTTP " + std::to_string(status);
        return false;
    }

    std::vector<char> buf(256 * 1024);
    for (;;) {
        if (cancel.load()) {
            err = "interrupted";
            return false;
        }
        DWORD read = 0;
        if (!WinHttpReadData(req.request, buf.data(), (DWORD)buf.size(), &read)) {
            err = WinErr("WinHttpReadData failed");
            return false;
        }
        if (read == 0) break;
        if (!sink(buf.data(), (size_t)read)) {
            err = "local write failed";
            return false;
        }
    }
    return true;
}

}  // namespace tg
