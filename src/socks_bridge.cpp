#include "socks_bridge.h"

#include <winsock2.h>
#include <ws2tcpip.h>  // InetPton

#include <windows.h>

#include <atomic>
#include <cctype>
#include <cstdio>
#include <cstring>
#include <cwchar>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

#include "util.h"

namespace tg {
namespace {

std::once_flag g_wsaOnce;
int g_wsaResult = 0;

void EnsureWsa() {
    std::call_once(g_wsaOnce, []() {
        WSADATA d{};
        g_wsaResult = WSAStartup(MAKEWORD(2, 2), &d);
    });
}

bool DebugOn() {
    static int v = -1;
    if (v < 0) {
        wchar_t buf[8];
        v = GetEnvironmentVariableW(L"TG_DEBUG_SOCKS_BRIDGE", buf, 8) > 0 ? 1 : 0;
    }
    return v != 0;
}

std::string Lower(std::string s) {
    for (char& c : s) c = (char)tolower((unsigned char)c);
    return s;
}

bool PctDecode(const std::string& in, std::string& out) {
    out.clear();
    for (size_t i = 0; i < in.size(); ++i) {
        if (in[i] == '%' && i + 2 < in.size() && isxdigit((unsigned char)in[i + 1]) &&
            isxdigit((unsigned char)in[i + 2])) {
            char hex[3] = {in[i + 1], in[i + 2], 0};
            out.push_back((char)strtol(hex, nullptr, 16));
            i += 2;
        } else {
            out.push_back(in[i]);
        }
    }
    return true;
}

void SetTimeouts(SOCKET s, DWORD recvMs) {
    DWORD t = recvMs;
    setsockopt(s, SOL_SOCKET, SO_RCVTIMEO, (const char*)&t, sizeof t);
    DWORD snd = 15000;
    setsockopt(s, SOL_SOCKET, SO_SNDTIMEO, (const char*)&snd, sizeof snd);
}

bool SendAll(SOCKET s, const char* data, size_t n) {
    while (n > 0) {
        int k = send(s, data, (int)n, 0);
        if (k <= 0) return false;
        data += k;
        n -= (size_t)k;
    }
    return true;
}

bool RecvExact(SOCKET s, char* buf, size_t n) {
    while (n > 0) {
        int k = recv(s, buf, (int)n, 0);
        if (k <= 0) return false;
        buf += k;
        n -= (size_t)k;
    }
    return true;
}

SOCKET ConnectTcp(const std::string& host, int port, std::string& err) {
    addrinfo hints{};
    hints.ai_family = AF_UNSPEC;
    hints.ai_socktype = SOCK_STREAM;
    hints.ai_protocol = IPPROTO_TCP;
    addrinfo* res = nullptr;
    std::string portStr = std::to_string(port);
    if (getaddrinfo(host.c_str(), portStr.c_str(), &hints, &res) != 0 || !res) {
        err = "cannot resolve proxy host " + host;
        return INVALID_SOCKET;
    }
    SOCKET s = INVALID_SOCKET;
    for (addrinfo* ai = res; ai; ai = ai->ai_next) {
        SOCKET cand = socket(ai->ai_family, ai->ai_socktype, ai->ai_protocol);
        if (cand == INVALID_SOCKET) continue;
        if (connect(cand, ai->ai_addr, (int)ai->ai_addrlen) == 0) {
            s = cand;
            break;
        }
        closesocket(cand);
    }
    freeaddrinfo(res);
    if (s == INVALID_SOCKET) err = "cannot connect to SOCKS5 proxy " + host + ":" + portStr;
    return s;
}

std::string SocksRepText(int rep) {
    switch (rep) {
        case 1: return "general SOCKS server failure";
        case 2: return "connection not allowed by ruleset";
        case 3: return "network unreachable";
        case 4: return "host unreachable";
        case 5: return "connection refused";
        case 6: return "TTL expired";
        case 7: return "command not supported";
        case 8: return "address type not supported";
        default: return "SOCKS error " + std::to_string(rep);
    }
}

SOCKET SocksConnect(const std::string& proxyHost, int proxyPort, const std::string& user,
                    const std::string& pass, const std::string& targetHost, int targetPort,
                    std::string& err) {
    SOCKET s = ConnectTcp(proxyHost, proxyPort, err);
    if (s == INVALID_SOCKET) return s;
    SetTimeouts(s, 30000);

    std::vector<char> greet;
    greet.push_back(5);
    if (!user.empty() || !pass.empty()) {
        greet.push_back(2);
        greet.push_back(0);  // no auth also offered
        greet.push_back(2);  // user/pass
    } else {
        greet.push_back(1);
        greet.push_back(0);
    }
    char sel[2] = {0, 0};
    if (!SendAll(s, greet.data(), greet.size()) || !RecvExact(s, sel, 2) || sel[0] != 5) {
        err = "SOCKS5 greeting failed";
        closesocket(s);
        return INVALID_SOCKET;
    }
    if ((unsigned char)sel[1] == 0xFF) {
        err = "SOCKS5 proxy rejected all auth methods";
        closesocket(s);
        return INVALID_SOCKET;
    }
    if (sel[1] == 2) {
        if (user.size() > 255 || pass.size() > 255) {
            err = "SOCKS5 credentials too long";
            closesocket(s);
            return INVALID_SOCKET;
        }
        std::vector<char> auth;
        auth.push_back(1);
        auth.push_back((char)user.size());
        auth.insert(auth.end(), user.begin(), user.end());
        auth.push_back((char)pass.size());
        auth.insert(auth.end(), pass.begin(), pass.end());
        char ar[2] = {0, 0};
        if (!SendAll(s, auth.data(), auth.size()) || !RecvExact(s, ar, 2) || ar[1] != 0) {
            err = "SOCKS5 authentication failed";
            closesocket(s);
            return INVALID_SOCKET;
        }
    } else if (sel[1] != 0) {
        err = "SOCKS5 proxy chose an unsupported auth method";
        closesocket(s);
        return INVALID_SOCKET;
    }

    std::vector<char> req;
    req.push_back(5);
    req.push_back(1);  // CONNECT
    req.push_back(0);
    in_addr v4{};
    in6_addr v6{};
    if (InetPtonA(AF_INET, targetHost.c_str(), &v4) == 1) {
        req.push_back(1);
        const char* p = (const char*)&v4;
        req.insert(req.end(), p, p + 4);
    } else if (InetPtonA(AF_INET6, targetHost.c_str(), &v6) == 1) {
        req.push_back(4);
        const char* p = (const char*)&v6;
        req.insert(req.end(), p, p + 16);
    } else {
        if (targetHost.empty() || targetHost.size() > 255) {
            err = "SOCKS5 target host invalid";
            closesocket(s);
            return INVALID_SOCKET;
        }
        req.push_back(3);
        req.push_back((char)targetHost.size());
        req.insert(req.end(), targetHost.begin(), targetHost.end());
    }
    req.push_back((char)((targetPort >> 8) & 0xFF));
    req.push_back((char)(targetPort & 0xFF));

    char rep[4] = {0, 0, 0, 0};
    if (!SendAll(s, req.data(), req.size()) || !RecvExact(s, rep, 4) || rep[0] != 5) {
        err = "SOCKS5 connect request failed";
        closesocket(s);
        return INVALID_SOCKET;
    }
    if (rep[1] != 0) {
        err = SocksRepText(rep[1]);
        closesocket(s);
        return INVALID_SOCKET;
    }
    size_t skip = 0;
    if (rep[3] == 1) skip = 4 + 2;
    else if (rep[3] == 4) skip = 16 + 2;
    else if (rep[3] == 3) {
        char len = 0;
        if (!RecvExact(s, &len, 1)) {
            closesocket(s);
            err = "SOCKS5 reply truncated";
            return INVALID_SOCKET;
        }
        skip = (size_t)(unsigned char)len + 2;
    } else {
        closesocket(s);
        err = "SOCKS5 reply has an unknown address type";
        return INVALID_SOCKET;
    }
    std::vector<char> rest(skip);
    if (skip && !RecvExact(s, rest.data(), skip)) {
        closesocket(s);
        err = "SOCKS5 reply truncated";
        return INVALID_SOCKET;
    }
    SetTimeouts(s, 60000);
    return s;
}

void SendHttpError(SOCKET s, int code, const char* reason) {
    char buf[256];
    int n = snprintf(buf, sizeof buf,
                     "HTTP/1.1 %d %s\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", code,
                     reason);
    if (n > 0) SendAll(s, buf, (size_t)n);
}

void Relay(SOCKET a, SOCKET b) {
    std::thread up([a, b]() {
        char buf[16384];
        for (;;) {
            int n = recv(a, buf, sizeof buf, 0);
            if (n <= 0) break;
            if (!SendAll(b, buf, (size_t)n)) break;
        }
        shutdown(b, SD_SEND);
    });
    char buf[16384];
    for (;;) {
        int n = recv(b, buf, sizeof buf, 0);
        if (n <= 0) break;
        if (!SendAll(a, buf, (size_t)n)) break;
    }
    shutdown(a, SD_SEND);
    up.join();
}

bool SplitAuthority(const std::string& auth, std::string& host, int& port, int defPort) {
    if (auth.empty()) return false;
    host.clear();
    port = defPort;
    if (auth[0] == '[') {
        size_t close = auth.find(']');
        if (close == std::string::npos) return false;
        host = auth.substr(1, close - 1);
        if (close + 1 < auth.size() && auth[close + 1] == ':')
            port = atoi(auth.c_str() + close + 2);
    } else {
        size_t first = auth.find(':');
        size_t last = auth.rfind(':');
        if (first != std::string::npos && first == last) {
            host = auth.substr(0, first);
            port = atoi(auth.c_str() + first + 1);
        } else {
            host = auth;
        }
    }
    return !host.empty() && port > 0 && port <= 65535;
}

// Rewrites "GET http://host/path HTTP/1.1" + headers into origin form and
// forces Connection: close, so one tunnel carries exactly one request.
std::string RewriteAbsoluteRequest(const std::string& method, const std::string& path,
                                   const std::string& version, const std::string& headers) {
    std::string out = method + " " + path + " " + version + "\r\n";
    bool conn = false;
    size_t pos = 0;
    while (pos < headers.size()) {
        size_t e = headers.find("\r\n", pos);
        if (e == std::string::npos) break;
        std::string line = headers.substr(pos, e - pos);
        pos = e + 2;
        if (line.empty()) break;
        std::string low = Lower(line);
        if (low.rfind("proxy-connection:", 0) == 0) continue;
        if (low.rfind("connection:", 0) == 0) {
            out += "Connection: close\r\n";
            conn = true;
            continue;
        }
        out += line;
        out += "\r\n";
    }
    if (!conn) out += "Connection: close\r\n";
    out += "\r\n";
    return out;
}

void HandleClient(SOCKET c, std::string proxyHost, int proxyPort, std::string user,
                  std::string pass) {
    SetTimeouts(c, 30000);
    std::string header;
    char buf[4096];
    while (header.size() < 65536) {
        size_t end = header.find("\r\n\r\n");
        if (end != std::string::npos) break;
        int n = recv(c, buf, sizeof buf, 0);
        if (n <= 0) return;
        header.append(buf, (size_t)n);
    }
    size_t end = header.find("\r\n\r\n");
    if (end == std::string::npos) {
        SendHttpError(c, 400, "Bad Request");
        return;
    }
    size_t lineEnd = header.find("\r\n");
    if (lineEnd == std::string::npos || lineEnd > end) {
        SendHttpError(c, 400, "Bad Request");
        return;
    }
    std::string first = header.substr(0, lineEnd);
    std::string rest = header.substr(lineEnd + 2);
    // METHOD target HTTP/1.1
    size_t sp1 = first.find(' ');
    size_t sp2 = sp1 == std::string::npos ? std::string::npos : first.find(' ', sp1 + 1);
    if (sp1 == std::string::npos || sp2 == std::string::npos) {
        SendHttpError(c, 400, "Bad Request");
        return;
    }
    std::string method = first.substr(0, sp1);
    std::string target = first.substr(sp1 + 1, sp2 - sp1 - 1);
    std::string version = first.substr(sp2 + 1);

    std::string upHost;
    int upPort = 0;
    bool tunnel = method == "CONNECT";
    std::string request;
    if (tunnel) {
        if (!SplitAuthority(target, upHost, upPort, 443)) {
            SendHttpError(c, 400, "Bad Request");
            return;
        }
    } else {
        std::string lowTarget = Lower(target);
        if (lowTarget.rfind("http://", 0) != 0) {
            // Only plain HTTP arrives as an absolute URI; HTTPS uses CONNECT.
            SendHttpError(c, 400, "Bad Request");
            return;
        }
        std::string restUrl = target.substr(7);
        size_t slash = restUrl.find('/');
        std::string auth = slash == std::string::npos ? restUrl : restUrl.substr(0, slash);
        std::string path = slash == std::string::npos ? "/" : restUrl.substr(slash);
        if (!SplitAuthority(auth, upHost, upPort, 80)) {
            SendHttpError(c, 400, "Bad Request");
            return;
        }
        request = RewriteAbsoluteRequest(method, path, version, rest);
    }

    std::string err;
    SOCKET up = SocksConnect(proxyHost, proxyPort, user, pass, upHost, upPort, err);
    if (up == INVALID_SOCKET) {
        if (DebugOn()) fprintf(stderr, "[socks-bridge] %s:%d: %s\n", upHost.c_str(), upPort,
                               err.c_str());
        SendHttpError(c, 502, "Bad Gateway");
        return;
    }
    if (tunnel) {
        static const char kOk[] = "HTTP/1.1 200 Connection established\r\n\r\n";
        if (!SendAll(c, kOk, sizeof(kOk) - 1)) {
            closesocket(up);
            return;
        }
    } else if (!SendAll(up, request.data(), request.size())) {
        closesocket(up);
        SendHttpError(c, 502, "Bad Gateway");
        return;
    }
    Relay(c, up);
    closesocket(up);
}

bool ParseProxySpec(const std::wstring& raw, std::string& host, int& port, std::string& user,
                    std::string& pass, std::string& err) {
    std::wstring s = raw;
    size_t scheme = s.find(L"://");
    if (scheme == std::wstring::npos) {
        err = "SOCKS5 proxy must be socks5://[user:pass@]host:port";
        return false;
    }
    std::wstring proto = s.substr(0, scheme);
    for (wchar_t& ch : proto) ch = (wchar_t)towlower(ch);
    if (proto != L"socks5" && proto != L"socks5h") {
        err = "unsupported proxy scheme (expected socks5://)";
        return false;
    }
    s = s.substr(scheme + 3);
    size_t at = s.rfind(L'@');
    if (at != std::wstring::npos) {
        std::wstring cred = s.substr(0, at);
        s = s.substr(at + 1);
        size_t colon = cred.find(L':');
        std::string u8 = util::W2U8(colon == std::wstring::npos ? cred : cred.substr(0, colon));
        std::string p8 =
            util::W2U8(colon == std::wstring::npos ? std::wstring() : cred.substr(colon + 1));
        PctDecode(u8, user);
        PctDecode(p8, pass);
    }
    std::wstring hostW;
    port = 1080;
    if (!s.empty() && s[0] == L'[') {
        size_t close = s.find(L']');
        if (close == std::wstring::npos) {
            err = "invalid IPv6 proxy address";
            return false;
        }
        hostW = s.substr(1, close - 1);
        if (close + 1 < s.size() && s[close + 1] == L':') port = _wtoi(s.c_str() + close + 2);
    } else {
        size_t colon = s.rfind(L':');
        if (colon != std::wstring::npos) {
            hostW = s.substr(0, colon);
            port = _wtoi(s.c_str() + colon + 1);
        } else {
            hostW = s;
        }
    }
    host = util::W2U8(hostW);
    if (host.empty() || port <= 0 || port > 65535) {
        err = "invalid SOCKS5 proxy address (host:port)";
        return false;
    }
    return true;
}

}  // namespace

struct SocksBridge::Impl {
    struct State {
        std::atomic<bool> stopping{false};
        SOCKET listener = INVALID_SOCKET;
        unsigned short port = 0;
        std::string host, user, pass;
        int upstreamPort = 0;
        std::thread acceptThread;
    };
    std::shared_ptr<State> st;
    std::wstring local;
};

SocksBridge::SocksBridge() : impl_(new Impl()) {}

SocksBridge::~SocksBridge() { Stop(); }

std::wstring SocksBridge::LocalAddress() const { return impl_->local; }

bool SocksBridge::Start(const std::wstring& spec, std::string& err) {
    Stop();
    EnsureWsa();
    if (g_wsaResult != 0) {
        err = "WSAStartup failed";
        return false;
    }
    auto st = std::make_shared<Impl::State>();
    std::string host, user, pass;
    int port = 0;
    if (!ParseProxySpec(spec, host, port, user, pass, err)) return false;
    st->host = host;
    st->user = user;
    st->pass = pass;
    st->upstreamPort = port;

    SOCKET ls = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (ls == INVALID_SOCKET) {
        err = "cannot create SOCKS bridge socket";
        return false;
    }
    BOOL yes = TRUE;
    setsockopt(ls, SOL_SOCKET, SO_EXCLUSIVEADDRUSE, (const char*)&yes, sizeof yes);
    sockaddr_in addr{};
    addr.sin_family = AF_INET;
    addr.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    addr.sin_port = 0;
    if (bind(ls, (sockaddr*)&addr, sizeof addr) != 0 || listen(ls, 16) != 0) {
        closesocket(ls);
        err = "cannot bind SOCKS bridge on 127.0.0.1";
        return false;
    }
    int len = sizeof addr;
    getsockname(ls, (sockaddr*)&addr, &len);
    st->listener = ls;
    st->port = ntohs(addr.sin_port);
    impl_->local = L"127.0.0.1:" + std::to_wstring(st->port);
    if (DebugOn()) {
        fprintf(stderr, "[socks-bridge] listening 127.0.0.1:%u via SOCKS5 %s:%d\n",
                (unsigned)st->port, host.c_str(), port);
        fflush(stderr);
    }

    st->acceptThread = std::thread([st]() {
        while (!st->stopping.load()) {
            SOCKET c = accept(st->listener, nullptr, nullptr);
            if (c == INVALID_SOCKET) break;
            std::thread([c, st]() {
                HandleClient(c, st->host, st->upstreamPort, st->user, st->pass);
                closesocket(c);
            }).detach();
        }
    });
    impl_->st = st;
    return true;
}

void SocksBridge::Stop() {
    auto st = impl_->st;
    if (!st) return;
    st->stopping.store(true);
    if (st->listener != INVALID_SOCKET) {
        closesocket(st->listener);
        st->listener = INVALID_SOCKET;
    }
    if (st->acceptThread.joinable()) st->acceptThread.join();
    impl_->st.reset();
    impl_->local.clear();
}

}  // namespace tg
