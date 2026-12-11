#include "util.h"

#include <windows.h>
#include <winhttp.h>

#include <algorithm>
#include <cctype>
#include <cmath>
#include <cstdio>
#include <cstdlib>

namespace util {

std::string W2U8(const std::wstring& w) {
    if (w.empty()) return {};
    int n = WideCharToMultiByte(CP_UTF8, 0, w.data(), (int)w.size(), nullptr, 0, nullptr, nullptr);
    if (n <= 0) return {};
    std::string s((size_t)n, '\0');
    WideCharToMultiByte(CP_UTF8, 0, w.data(), (int)w.size(), s.data(), n, nullptr, nullptr);
    return s;
}

std::wstring U82W(const std::string& s) {
    if (s.empty()) return {};
    int n = MultiByteToWideChar(CP_UTF8, 0, s.data(), (int)s.size(), nullptr, 0);
    if (n <= 0) return {};
    std::wstring w((size_t)n, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, s.data(), (int)s.size(), w.data(), n);
    return w;
}

std::string FormatBytes(uint64_t n) {
    static const char* units[] = {"B", "KB", "MB", "GB", "TB"};
    char buf[64];
    double v = (double)n;
    int u = 0;
    while (v >= 1024.0 && u < 4) {
        v /= 1024.0;
        ++u;
    }
    if (u == 0)
        snprintf(buf, sizeof(buf), "%llu B", (unsigned long long)n);
    else
        snprintf(buf, sizeof(buf), "%.2f %s", v, units[u]);
    return buf;
}

std::string FormatSpeed(double bytesPerSec) {
    static const char* units[] = {"B/s", "KB/s", "MB/s", "GB/s"};
    char buf[64];
    double v = bytesPerSec;
    int u = 0;
    while (v >= 1024.0 && u < 3) {
        v /= 1024.0;
        ++u;
    }
    snprintf(buf, sizeof(buf), "%.2f %s", v, units[u]);
    return buf;
}

std::string FormatEta(double seconds) {
    if (!(seconds >= 0.0) || !std::isfinite(seconds)) return "--:--";
    long long s = (long long)seconds;
    char buf[32];
    if (s >= 3600)
        snprintf(buf, sizeof(buf), "%lld:%02lld:%02lld", s / 3600, (s % 3600) / 60, s % 60);
    else
        snprintf(buf, sizeof(buf), "%02lld:%02lld", s / 60, s % 60);
    return buf;
}

std::string FormatDuration(double seconds) {
    char buf[64];
    snprintf(buf, sizeof(buf), "%.2f s", seconds);
    return buf;
}

std::string ToLower(std::string s) {
    for (char& c : s) c = (char)std::tolower((unsigned char)c);
    return s;
}

bool ParseU64(const std::string& s, uint64_t& out) {
    if (s.empty()) return false;
    uint64_t v = 0;
    for (char c : s) {
        if (c < '0' || c > '9') return false;
        v = v * 10 + (uint64_t)(c - '0');
    }
    out = v;
    return true;
}

bool WriteFileAtomic(const std::wstring& path, const std::string& data) {
    if (path.empty()) return false;
    std::wstring tmp = path + L".tmp." + std::to_wstring(GetCurrentProcessId());
    HANDLE h = CreateFileW(tmp.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS,
                           FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return false;
    bool ok = true;
    size_t off = 0;
    while (off < data.size()) {
        DWORD chunk = (DWORD)std::min<size_t>(data.size() - off, 1u << 20);
        DWORD written = 0;
        if (!WriteFile(h, data.data() + off, chunk, &written, nullptr) || written == 0) {
            ok = false;
            break;
        }
        off += written;
    }
    if (ok) ok = FlushFileBuffers(h) != FALSE;
    CloseHandle(h);
    if (ok) {
        ok = MoveFileExW(tmp.c_str(), path.c_str(),
                         MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH) != FALSE;
    }
    if (!ok) DeleteFileW(tmp.c_str());
    return ok;
}

std::string UrlDecode(const std::string& s) {
    std::string out;
    out.reserve(s.size());
    for (size_t i = 0; i < s.size(); ++i) {
        if (s[i] == '%' && i + 2 < s.size() && std::isxdigit((unsigned char)s[i + 1]) &&
            std::isxdigit((unsigned char)s[i + 2])) {
            auto hex = [](char c) -> int {
                if (c >= '0' && c <= '9') return c - '0';
                c = (char)std::tolower((unsigned char)c);
                return c - 'a' + 10;
            };
            out.push_back((char)((hex(s[i + 1]) << 4) | hex(s[i + 2])));
            i += 2;
        } else {
            out.push_back(s[i]);
        }
    }
    return out;
}

std::wstring SanitizeFileName(const std::wstring& name) {
    std::wstring out;
    out.reserve(name.size());
    for (wchar_t c : name) {
        if (c < 32 || wcschr(L"<>:\"/\\|?*", c) != nullptr)
            out.push_back(L'_');
        else
            out.push_back(c);
    }
    while (!out.empty() && (out.back() == L' ' || out.back() == L'.')) out.pop_back();
    const size_t kMax = 120;
    if (out.size() > kMax) out.resize(kMax);
    if (out == L"." || out == L"..") out.clear();
    return out;
}

std::wstring UrlLastSegment(const std::wstring& url) {
    URL_COMPONENTS uc{};
    uc.dwStructSize = sizeof(uc);
    uc.dwSchemeLength = (DWORD)-1;
    uc.dwHostNameLength = (DWORD)-1;
    uc.dwUrlPathLength = (DWORD)-1;
    uc.dwExtraInfoLength = (DWORD)-1;
    if (!WinHttpCrackUrl(url.c_str(), (DWORD)url.size(), 0, &uc) || !uc.lpszUrlPath) return L"";
    std::wstring path(uc.lpszUrlPath, uc.dwUrlPathLength);
    size_t pos = path.find_last_of(L'/');
    std::wstring last = (pos == std::wstring::npos) ? path : path.substr(pos + 1);
    std::string decoded = UrlDecode(W2U8(last));
    return SanitizeFileName(U82W(decoded));
}

std::wstring FileNameFromUrl(const std::wstring& url) {
    std::wstring name = UrlLastSegment(url);
    return name.empty() ? L"download.bin" : name;
}

std::vector<std::wstring> ExpandUrlPattern(const std::wstring& url) {
    std::vector<std::wstring> out;
    auto allDigits = [](const std::wstring& s) {
        if (s.empty() || s.size() > 9) return false;
        for (wchar_t c : s)
            if (c < L'0' || c > L'9') return false;
        return true;
    };
    for (size_t i = 0; i + 4 < url.size(); ++i) {
        if (url[i] != L'[') continue;
        size_t dash = url.find(L'-', i + 1);
        if (dash == std::wstring::npos) continue;
        size_t close = url.find(L']', dash + 1);
        if (close == std::wstring::npos) continue;
        std::wstring a = url.substr(i + 1, dash - i - 1);
        std::wstring b = url.substr(dash + 1, close - dash - 1);
        if (!allDigits(a) || !allDigits(b)) continue;
        uint64_t start = _wcstoui64(a.c_str(), nullptr, 10);
        uint64_t end = _wcstoui64(b.c_str(), nullptr, 10);
        if (start > end || end - start + 1 > 1000) continue;
        std::wstring prefix = url.substr(0, i);
        std::wstring suffix = url.substr(close + 1);
        size_t width = a.size();
        for (uint64_t n = start; n <= end; ++n) {
            std::wstring num = std::to_wstring(n);
            while (num.size() < width) num.insert(num.begin(), L'0');
            out.push_back(prefix + num + suffix);
        }
        return out;
    }
    return out;
}

std::string ResolveUrl(const std::string& base, const std::string& ref) {
    if (ref.empty()) return base;
    if (ref.rfind("http://", 0) == 0 || ref.rfind("https://", 0) == 0) return ref;
    size_t schemeEnd = base.find("://");
    if (schemeEnd == std::string::npos) return ref;
    std::string scheme = base.substr(0, schemeEnd);
    size_t authStart = schemeEnd + 3;
    size_t pathStart = base.find('/', authStart);
    std::string origin = base.substr(0, pathStart == std::string::npos ? base.size() : pathStart);
    if (ref[0] == '#') return base;
    if (ref[0] == '?') {
        std::string path = pathStart == std::string::npos ? "/" : base.substr(pathStart);
        size_t q = path.find('?');
        if (q != std::string::npos) path.resize(q);
        return origin + path + ref;
    }
    if (ref.rfind("//", 0) == 0) return scheme + ":" + ref;
    std::string path;
    if (ref[0] == '/') {
        path = ref;
    } else {
        std::string basePath = pathStart == std::string::npos ? "/" : base.substr(pathStart);
        size_t q = basePath.find('?');
        if (q != std::string::npos) basePath.resize(q);
        size_t slash = basePath.rfind('/');
        std::string dir = slash == std::string::npos ? "/" : basePath.substr(0, slash + 1);
        path = dir + ref;
    }
    // Normalize "." and ".." path segments, keeping any query/fragment and a
    // trailing slash (directories such as a DASH BaseURL "./" must stay
    // directories, otherwise later relative references resolve one level up).
    std::string suffix;
    size_t cut = path.find_first_of("?#");
    if (cut != std::string::npos) {
        suffix = path.substr(cut);
        path.resize(cut);
    }
    bool trailingSlash = !path.empty() && path.back() == '/';
    std::vector<std::string> parts;
    size_t i = 0;
    while (i <= path.size()) {
        size_t j = path.find('/', i);
        std::string part = path.substr(i, j == std::string::npos ? std::string::npos : j - i);
        if (part == "..") {
            if (!parts.empty()) parts.pop_back();
        } else if (!part.empty() && part != ".") {
            parts.push_back(part);
        }
        if (j == std::string::npos) break;
        i = j + 1;
    }
    std::string out = "/";
    for (size_t k = 0; k < parts.size(); ++k) {
        if (k) out += "/";
        out += parts[k];
    }
    if (trailingSlash && !parts.empty()) out += "/";
    return origin + out + suffix;
}

}  // namespace util
