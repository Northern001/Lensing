#pragma once
#include <memory>
#include <string>

namespace tg {

// A loopback HTTP proxy that forwards through an upstream SOCKS5 server.
//
// WinHTTP has no SOCKS support. Instead of re-implementing HTTP, the app
// points WinHTTP at this tiny local proxy, which speaks SOCKS5 for every
// connection. HTTPS keeps working because CONNECT is tunneled end-to-end
// (TLS is negotiated between WinHTTP and the origin, not with us).
//
// Spec: socks5://[user:pass@]host:port (socks5h:// accepted, alias).
class SocksBridge {
public:
    SocksBridge();
    ~SocksBridge();
    SocksBridge(const SocksBridge&) = delete;
    SocksBridge& operator=(const SocksBridge&) = delete;

    bool Start(const std::wstring& spec, std::string& err);
    void Stop();

    // "127.0.0.1:<port>" while running, empty otherwise.
    std::wstring LocalAddress() const;

private:
    struct Impl;
    std::unique_ptr<Impl> impl_;
};

}  // namespace tg
