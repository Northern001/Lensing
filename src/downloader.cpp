#include "downloader.h"

#include <windows.h>

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cstdio>
#include <cwctype>
#include <deque>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <map>
#include <mutex>
#include <set>
#include <sstream>
#include <thread>
#include <vector>

#include "progress.h"
#include "filename.h"
#include "dash.h"
#include "hls.h"
#include "ratelimit.h"
#include "sha256.h"
#include "util.h"

namespace fs = std::filesystem;

namespace tg {

namespace {

std::atomic<bool>* g_cancelPtr = nullptr;
std::atomic<bool> g_shutdown{false};

BOOL WINAPI CtrlHandler(DWORD type) {
    if (type == CTRL_C_EVENT || type == CTRL_BREAK_EVENT) {
        g_shutdown.store(true);
        if (g_cancelPtr) g_cancelPtr->store(true);
        return TRUE;
    }
    return FALSE;
}

void EnsureCtrlHandler() {
    static bool installed = []() {
        SetConsoleCtrlHandler(CtrlHandler, TRUE);
        return true;
    }();
    (void)installed;
}

// ---------------------------------------------------------------------------
// Resume state file
//
//   TGSTATE 1
//   url <percent-encoded-free utf-8 url>
//   size <total bytes>
//   chunk <chunk bytes>
//   count <chunk count>
//   etag <opaque validator>     (optional; used to detect changed resources)
//   mtime <http-date>           (optional fallback validator)
//   c12;            <- one completed-chunk record per line (';' terminator so
//   c13;               a line torn by a crash is simply ignored)
// ---------------------------------------------------------------------------

constexpr const char* kStateMagic = "TGSTATE 1";

enum class StateStatus { None, Valid, Mismatch, Corrupt };

struct StateData {
    StateStatus status = StateStatus::None;
    std::string error;
    std::vector<uint64_t> done;
    std::string etag;   // UTF-8 validator captured when the state was written
    std::string mtime;  // UTF-8 Last-Modified fallback
};

std::wstring StatePathOf(const std::wstring& out) { return out + L".tgstate"; }

// Short label for mirror statistics (host part of the URL).
std::string SourceLabel(const std::wstring& url) {
    std::string u = util::W2U8(url);
    size_t scheme = u.find("://");
    size_t start = scheme == std::string::npos ? 0 : scheme + 3;
    size_t end = u.find('/', start);
    std::string host = u.substr(start, end == std::string::npos ? std::string::npos : end - start);
    return host.empty() ? "source" : host;
}

// Append " (n)" before the extension until neither the file nor its resume
// state exists (serve mode uses this to avoid clobbering earlier downloads).
// Names are also reserved in-process until the owning Downloader is destroyed,
// so concurrent tasks that resolve names before creating their files cannot
// pick the same slot (unlimited concurrency made this race easy to hit).
std::mutex g_nameMutex;
std::set<std::wstring> g_reservedNames;
std::map<std::wstring, HANDLE> g_nameLocks;

// Cross-process reservation: a tiny lock file in %TEMP%\TurboGet-locks,
// held with FILE_FLAG_DELETE_ON_CLOSE. A crashed process closes its handles,
// so the lock disappears; an orphan older than an hour is treated as stale.
std::wstring LockPathForKey(const std::wstring& key) {
    wchar_t tmp[MAX_PATH] = {0};
    DWORD n = GetTempPathW(MAX_PATH, tmp);
    std::wstring dir = (n > 0 && n < MAX_PATH) ? std::wstring(tmp, n) : L".\\";
    dir += L"TurboGet-locks";
    CreateDirectoryW(dir.c_str(), nullptr);
    uint64_t h = 1469598103934665603ULL;
    for (unsigned char c : util::W2U8(key)) {
        h ^= c;
        h *= 1099511628211ULL;
    }
    wchar_t name[40];
    swprintf(name, 40, L"%016llx.lock", (unsigned long long)h);
    return dir + L"\\" + name;
}

HANDLE AcquireGlobalNameLock(const std::wstring& key) {
    const std::wstring path = LockPathForKey(key);
    for (int attempt = 0; attempt < 2; ++attempt) {
        HANDLE h = CreateFileW(path.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW,
                               FILE_ATTRIBUTE_TEMPORARY | FILE_FLAG_DELETE_ON_CLOSE, nullptr);
        if (h != INVALID_HANDLE_VALUE) return h;
        DWORD e = GetLastError();
        if (e != ERROR_FILE_EXISTS && e != ERROR_ALREADY_EXISTS) return INVALID_HANDLE_VALUE;
        WIN32_FILE_ATTRIBUTE_DATA fad{};
        if (!GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &fad))
            return INVALID_HANDLE_VALUE;
        ULARGE_INTEGER ft;
        ft.LowPart = fad.ftLastWriteTime.dwLowDateTime;
        ft.HighPart = fad.ftLastWriteTime.dwHighDateTime;
        FILETIME nowFile;
        GetSystemTimeAsFileTime(&nowFile);
        ULARGE_INTEGER now;
        now.LowPart = nowFile.dwLowDateTime;
        now.HighPart = nowFile.dwHighDateTime;
        if (now.QuadPart > ft.QuadPart && now.QuadPart - ft.QuadPart > 3600ULL * 10000000ULL) {
            DeleteFileW(path.c_str());
            continue;
        }
        return INVALID_HANDLE_VALUE;
    }
    return INVALID_HANDLE_VALUE;
}

int HttpStatusFromError(const std::string& err) {
    size_t p = err.find("HTTP ");
    if (p == std::string::npos) return 0;
    int code = atoi(err.c_str() + p + 5);
    return code >= 100 && code < 600 ? code : 0;
}

std::wstring NameKey(const fs::path& p) {
    std::error_code ec;
    fs::path abs = fs::absolute(p, ec);
    std::wstring s = (ec ? p : abs).lexically_normal().wstring();
    std::transform(s.begin(), s.end(), s.begin(),
                   [](wchar_t c) { return (wchar_t)std::towlower(c); });
    return s;
}

void ReleaseReservedName(const std::wstring& key) {
    if (key.empty()) return;
    HANDLE lock = INVALID_HANDLE_VALUE;
    {
        std::lock_guard<std::mutex> lk(g_nameMutex);
        g_reservedNames.erase(key);
        auto it = g_nameLocks.find(key);
        if (it != g_nameLocks.end()) {
            lock = it->second;
            g_nameLocks.erase(it);
        }
    }
    if (lock != INVALID_HANDLE_VALUE) CloseHandle(lock);
}

fs::path UniquePath(const fs::path& desired, std::wstring* reservedKey) {
    std::error_code ec;
    auto onDisk = [&](const fs::path& p) {
        return fs::exists(p, ec) || fs::exists(fs::path(p.wstring() + L".tgstate"), ec);
    };
    std::lock_guard<std::mutex> lk(g_nameMutex);
    auto tryPath = [&](const fs::path& p) {
        if (onDisk(p)) return false;
        std::wstring key = NameKey(p);
        if (g_reservedNames.count(key)) return false;
        HANDLE lock = AcquireGlobalNameLock(key);
        if (lock == INVALID_HANDLE_VALUE) return false;
        if (onDisk(p)) {  // another process may have created it while we waited
            CloseHandle(lock);
            return false;
        }
        g_reservedNames.insert(key);
        g_nameLocks[key] = lock;
        if (reservedKey) *reservedKey = key;
        return true;
    };
    if (tryPath(desired)) return desired;
    fs::path dir = desired.parent_path();
    std::wstring stem = desired.stem().wstring();
    std::wstring ext = desired.extension().wstring();
    for (int i = 1; i < 1000; ++i) {
        fs::path candidate = dir / (stem + L" (" + std::to_wstring(i) + L")" + ext);
        if (tryPath(candidate)) return candidate;
    }
    return desired;
}

// ---------------------------------------------------------------------------
// FTP / FTPS via the system curl.exe (Schannel). Windows 10/11 ship curl with
// ftp/ftps support; WinHTTP cannot speak FTP, so this keeps one task model,
// progress and resume without a separate TLS stack.
// ---------------------------------------------------------------------------
std::wstring FindCurl() {
    wchar_t sys[MAX_PATH];
    UINT n = GetSystemDirectoryW(sys, MAX_PATH);
    if (n > 0 && n < MAX_PATH) {
        std::wstring p = std::wstring(sys, n) + L"\\curl.exe";
        std::error_code ec;
        if (fs::exists(p, ec)) return p;
    }
    wchar_t found[MAX_PATH];
    if (SearchPathW(nullptr, L"curl.exe", nullptr, MAX_PATH, found, nullptr) > 0)
        return found;
    return L"";
}

std::wstring QuoteArg(const std::wstring& a) {
    std::wstring s = L"\"";
    for (wchar_t c : a) {
        if (c == L'"') s += L"\\\"";
        else s += c;
    }
    s += L"\"";
    return s;
}

std::wstring TempFile(const wchar_t* tag) {
    wchar_t tmp[MAX_PATH];
    DWORD n = GetTempPathW(MAX_PATH, tmp);
    std::wstring dir = (n > 0 && n < MAX_PATH) ? std::wstring(tmp, n) : L".\\";
    static std::atomic<int> seq{0};
    return dir + L"tgcurl-" + std::to_wstring(GetCurrentProcessId()) + L"-" + tag + L"-" +
           std::to_wstring(seq.fetch_add(1)) + L".tmp";
}

std::string ReadFileBytes(const std::wstring& path) {
    std::ifstream in(fs::path(path), std::ios::binary);
    if (!in) return "";
    return std::string((std::istreambuf_iterator<char>(in)), std::istreambuf_iterator<char>());
}

struct CurlRun {
    bool started = false;
    DWORD code = (DWORD)-1;
    std::string out, err;
};

HANDLE OpenInheritable(const std::wstring& path, DWORD access, DWORD disposition) {
    SECURITY_ATTRIBUTES sa{};
    sa.nLength = sizeof(sa);
    sa.bInheritHandle = TRUE;
    return CreateFileW(path.c_str(), access, FILE_SHARE_READ | FILE_SHARE_WRITE, &sa, disposition,
                       FILE_ATTRIBUTE_TEMPORARY, nullptr);
}

// Runs curl to completion, capturing stdout/stderr (small outputs only).
bool RunCurlCapture(const std::wstring& curl, const std::wstring& args, CurlRun& r) {
    r = CurlRun{};
    const std::wstring outPath = TempFile(L"out");
    const std::wstring errPath = TempFile(L"err");
    HANDLE hOut = OpenInheritable(outPath, GENERIC_WRITE | GENERIC_READ, CREATE_ALWAYS);
    HANDLE hErr = OpenInheritable(errPath, GENERIC_WRITE | GENERIC_READ, CREATE_ALWAYS);
    HANDLE hIn = OpenInheritable(L"NUL", GENERIC_READ, OPEN_EXISTING);
    if (hOut == INVALID_HANDLE_VALUE || hErr == INVALID_HANDLE_VALUE ||
        hIn == INVALID_HANDLE_VALUE) {
        if (hOut != INVALID_HANDLE_VALUE) CloseHandle(hOut);
        if (hErr != INVALID_HANDLE_VALUE) CloseHandle(hErr);
        if (hIn != INVALID_HANDLE_VALUE) CloseHandle(hIn);
        DeleteFileW(outPath.c_str());
        DeleteFileW(errPath.c_str());
        return false;
    }
    STARTUPINFOW si{};
    si.cb = sizeof(si);
    si.dwFlags = STARTF_USESTDHANDLES;
    si.hStdInput = hIn;
    si.hStdOutput = hOut;
    si.hStdError = hErr;
    PROCESS_INFORMATION pi{};
    std::wstring cmd = QuoteArg(curl) + L" " + args;
    std::vector<wchar_t> buf(cmd.begin(), cmd.end());
    buf.push_back(L'\0');
    r.started = CreateProcessW(nullptr, buf.data(), nullptr, nullptr, TRUE, CREATE_NO_WINDOW,
                               nullptr, nullptr, &si, &pi) != FALSE;
    if (r.started) {
        WaitForSingleObject(pi.hProcess, INFINITE);
        GetExitCodeProcess(pi.hProcess, &r.code);
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
    }
    CloseHandle(hOut);
    CloseHandle(hErr);
    CloseHandle(hIn);
    r.out = ReadFileBytes(outPath);
    r.err = ReadFileBytes(errPath);
    DeleteFileW(outPath.c_str());
    DeleteFileW(errPath.c_str());
    return r.started;
}

struct FtpTarget {
    std::wstring cleanUrl, user, pass;
    bool hasUser = false;
};

FtpTarget ParseFtpUrl(const std::wstring& url, const std::wstring& optUser,
                      const std::wstring& optPass) {
    FtpTarget t;
    size_t scheme = url.find(L"://");
    if (scheme == std::wstring::npos) {
        t.cleanUrl = url;
    } else {
        std::wstring rest = url.substr(scheme + 3);
        size_t slash = rest.find(L'/');
        std::wstring authority = slash == std::wstring::npos ? rest : rest.substr(0, slash);
        std::wstring tail = slash == std::wstring::npos ? L"" : rest.substr(slash);
        size_t at = authority.rfind(L'@');
        if (at != std::wstring::npos) {
            std::string info = util::W2U8(authority.substr(0, at));
            authority = authority.substr(at + 1);
            size_t colon = info.find(':');
            t.user = util::U82W(util::UrlDecode(colon == std::string::npos
                                                   ? info
                                                   : info.substr(0, colon)));
            if (colon != std::string::npos)
                t.pass = util::U82W(util::UrlDecode(info.substr(colon + 1)));
            t.hasUser = true;
        }
        t.cleanUrl = url.substr(0, scheme + 3) + authority + tail;
    }
    if (!t.hasUser && !optUser.empty()) {
        t.user = optUser;
        t.pass = optPass;
        t.hasUser = true;
    }
    return t;
}

DownloadResult DownloadFtp(const DownloadOptions& opt, std::atomic<bool>& cancel,
                           std::wstring* nameReservation) {
    DownloadResult res;
    const auto t0 = std::chrono::steady_clock::now();
    auto stamp = [&]() {
        res.seconds = std::chrono::duration<double>(std::chrono::steady_clock::now() - t0).count();
    };
    const std::wstring curl = FindCurl();
    if (curl.empty()) {
        res.error = "curl.exe not found (Windows 10/11 includes it)";
        res.exitCode = 1;
        stamp();
        return res;
    }
    FtpTarget ftp = ParseFtpUrl(opt.url, opt.ftpUser, opt.ftpPass);
    if (!opt.quiet) PrintLine("[TurboGet] FTP: " + util::W2U8(ftp.cleanUrl));

    std::wstring resolved = opt.outputPath;
    if (resolved.empty()) {
        std::wstring name = filename::Choose(opt.url, L"", L"", L"");
        fs::path p = opt.outputDir.empty() ? fs::path(name) : fs::path(opt.outputDir) / name;
        if (opt.autoRename) p = UniquePath(p, nameReservation);
        resolved = p.wstring();
        if (!opt.quiet) PrintLine("[TurboGet] File: " + util::W2U8(resolved));
    }
    res.outputPath = resolved;
    if (opt.onOutput) opt.onOutput(resolved);

    std::error_code ec;
    uint64_t localBytes = fs::exists(resolved, ec) ? fs::file_size(resolved, ec) : 0;
    if (ec) localBytes = 0;
    if (opt.force && fs::exists(resolved, ec)) {
        fs::remove(resolved, ec);
        localBytes = 0;
    }

    // SIZE via curl -I (FTP HEAD prints Content-Length).
    uint64_t total = 0;
    {
        std::wstring args = L"-sS -I --connect-timeout 10 --max-time 30";
        if (!opt.proxy.empty()) args += L" --proxy " + QuoteArg(opt.proxy);
        if (ftp.hasUser) args += L" -u " + QuoteArg(ftp.user + L":" + ftp.pass);
        args += L" --url " + QuoteArg(ftp.cleanUrl);
        CurlRun head;
        if (RunCurlCapture(curl, args, head) && head.code == 0) {
            std::string lower = util::ToLower(head.out);
            size_t pos = lower.find("content-length:");
            if (pos != std::string::npos) {
                size_t end = lower.find_first_of("\r\n", pos);
                std::string num = head.out.substr(pos + 15,
                                                  end == std::string::npos ? std::string::npos
                                                                           : end - pos - 15);
                total = strtoull(num.c_str(), nullptr, 10);
            }
        }
    }
    if (localBytes > 0 && total > 0 && localBytes >= total && !opt.force) {
        res.error = "output file already exists (use --force to overwrite)";
        res.exitCode = 2;
        stamp();
        return res;
    }
    bool resume = localBytes > 0 && (total == 0 || localBytes < total);
    if (!opt.quiet) {
        if (total) PrintLine("[TurboGet] Size: " + util::FormatBytes(total));
        if (resume)
            PrintLine("[TurboGet] Resume: from " + util::FormatBytes(localBytes));
    }

    auto currentBytes = [&]() -> uint64_t {
        std::error_code ec2;
        auto sz = fs::file_size(fs::path(resolved), ec2);
        return ec2 ? 0 : sz;
    };

    bool cancelled = false;
    DWORD code = (DWORD)-1;
    std::string errText;
    for (int attempt = 0; attempt < 2; ++attempt) {
        std::wstring args = L"-sS --fail --ftp-pasv --connect-timeout 15 --retry 2 --retry-delay 1";
        if (!opt.proxy.empty()) args += L" --proxy " + QuoteArg(opt.proxy);
        if (ftp.hasUser) args += L" -u " + QuoteArg(ftp.user + L":" + ftp.pass);
        if (resume) args += L" -C -";
        if (opt.limitBytesPerSec)
            args += L" --limit-rate " + std::to_wstring(opt.limitBytesPerSec);
        args += L" -o " + QuoteArg(resolved) + L" --url " + QuoteArg(ftp.cleanUrl);

        const std::wstring errPath = TempFile(L"err");
        HANDLE hErr = OpenInheritable(errPath, GENERIC_WRITE | GENERIC_READ, CREATE_ALWAYS);
        HANDLE hOut = OpenInheritable(L"NUL", GENERIC_WRITE, OPEN_EXISTING);
        HANDLE hIn = OpenInheritable(L"NUL", GENERIC_READ, OPEN_EXISTING);
        if (hErr == INVALID_HANDLE_VALUE || hOut == INVALID_HANDLE_VALUE ||
            hIn == INVALID_HANDLE_VALUE) {
            if (hErr != INVALID_HANDLE_VALUE) CloseHandle(hErr);
            if (hOut != INVALID_HANDLE_VALUE) CloseHandle(hOut);
            if (hIn != INVALID_HANDLE_VALUE) CloseHandle(hIn);
            DeleteFileW(errPath.c_str());
            res.error = "cannot prepare curl process";
            res.exitCode = 1;
            stamp();
            return res;
        }
        STARTUPINFOW si{};
        si.cb = sizeof(si);
        si.dwFlags = STARTF_USESTDHANDLES;
        si.hStdInput = hIn;
        si.hStdOutput = hOut;
        si.hStdError = hErr;
        PROCESS_INFORMATION pi{};
        std::wstring cmd = QuoteArg(curl) + L" " + args;
        std::vector<wchar_t> buf(cmd.begin(), cmd.end());
        buf.push_back(L'\0');
        BOOL started = CreateProcessW(nullptr, buf.data(), nullptr, nullptr, TRUE,
                                      CREATE_NO_WINDOW, nullptr, nullptr, &si, &pi);
        if (!started) {
            CloseHandle(hErr);
            CloseHandle(hOut);
            CloseHandle(hIn);
            DeleteFileW(errPath.c_str());
            res.error = "cannot start curl";
            res.exitCode = 1;
            stamp();
            return res;
        }
        for (;;) {
            DWORD w = WaitForSingleObject(pi.hProcess, 100);
            uint64_t sz = currentBytes();
            if (opt.onProgress) opt.onProgress(sz, total ? total : 0);
            if (w == WAIT_OBJECT_0) break;
            if (cancel.load()) {
                TerminateProcess(pi.hProcess, 130);
                WaitForSingleObject(pi.hProcess, 2000);
                cancelled = true;
                break;
            }
        }
        GetExitCodeProcess(pi.hProcess, &code);
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        CloseHandle(hErr);
        CloseHandle(hOut);
        CloseHandle(hIn);
        errText = ReadFileBytes(errPath);
        DeleteFileW(errPath.c_str());
        if (cancelled) break;
        if (code == 0) break;
        // Server without REST: restart once from scratch.
        std::string lowErr = util::ToLower(errText);
        if (resume && (code == 33 || lowErr.find("resume") != std::string::npos ||
                       lowErr.find("rest") != std::string::npos)) {
            fs::remove(fs::path(resolved), ec);
            resume = false;
            localBytes = 0;
            if (opt.onProgress) opt.onProgress(0, total);
            continue;
        }
        break;
    }

    if (cancelled) {
        res.cancelled = true;
        res.error = "interrupted; re-run to resume";
        res.exitCode = 130;
        res.size = currentBytes();
        stamp();
        return res;
    }
    if (code != 0) {
        std::string msg = errText;
        size_t a = msg.find_first_not_of(" \t\r\n");
        size_t b = msg.find_last_not_of(" \t\r\n");
        if (a != std::string::npos) msg = msg.substr(a, b - a + 1);
        res.error = "ftp failed (curl " + std::to_string(code) + ")" +
                    (msg.empty() ? "" : ": " + msg);
        res.exitCode = 5;
        stamp();
        return res;
    }

    uint64_t finalSize = currentBytes();
    if (total > 0 && finalSize != total) {
        res.error = "size mismatch: expected " + std::to_string(total) + " bytes, got " +
                    std::to_string(finalSize);
        res.exitCode = 5;
        stamp();
        return res;
    }
    if (opt.onProgress) opt.onProgress(finalSize, finalSize);
    std::string hashErr;
    res.sha256Hex = Sha256OfFile(resolved, hashErr);
    if (res.sha256Hex.empty())
        PrintLine("[TurboGet] Warning: SHA-256 unavailable: " + hashErr);
    res.ok = true;
    res.size = finalSize;
    stamp();
    return res;
}

StateData ReadState(const std::wstring& path, const std::string& urlUtf8, uint64_t size,
                    uint64_t chunkSize, uint64_t chunkCount) {
    StateData st;
    std::ifstream in(fs::path(path), std::ios::binary);
    if (!in) {
        st.status = StateStatus::None;
        return st;
    }
    std::string line;
    if (!std::getline(in, line)) {
        st.status = StateStatus::Corrupt;
        st.error = "empty state file";
        return st;
    }
    if (!line.empty() && line.back() == '\r') line.pop_back();
    if (line != kStateMagic) {
        st.status = StateStatus::Corrupt;
        st.error = "unrecognized state file";
        return st;
    }
    bool haveUrl = false, haveSize = false, haveChunk = false, haveCount = false;
    std::string sUrl;
    uint64_t sSize = 0, sChunk = 0, sCount = 0;
    while (std::getline(in, line)) {
        if (!line.empty() && line.back() == '\r') line.pop_back();
        if (line.empty()) continue;
        if (line.rfind("url ", 0) == 0) {
            sUrl = line.substr(4);
            haveUrl = true;
        } else if (line.rfind("size ", 0) == 0) {
            haveSize = util::ParseU64(line.substr(5), sSize);
        } else if (line.rfind("chunk ", 0) == 0) {
            haveChunk = util::ParseU64(line.substr(6), sChunk);
        } else if (line.rfind("count ", 0) == 0) {
            haveCount = util::ParseU64(line.substr(6), sCount);
        } else if (line.rfind("etag ", 0) == 0) {
            st.etag = line.substr(5);
        } else if (line.rfind("mtime ", 0) == 0) {
            st.mtime = line.substr(6);
        } else if (line.size() >= 3 && line.front() == 'c' && line.back() == ';') {
            uint64_t idx = 0;
            if (util::ParseU64(line.substr(1, line.size() - 2), idx) && idx < chunkCount)
                st.done.push_back(idx);
            // Anything else (torn line after a crash) is ignored on purpose.
        }
    }
    if (!haveUrl || !haveSize || !haveChunk || !haveCount) {
        st.status = StateStatus::Corrupt;
        st.error = "incomplete state header";
        return st;
    }
    if (sUrl != urlUtf8 || sSize != size || sChunk != chunkSize || sCount != chunkCount) {
        st.status = StateStatus::Mismatch;
        st.error = "state file belongs to a different download";
        return st;
    }
    st.status = StateStatus::Valid;
    return st;
}

// Read just the header of an existing state file to reuse its chunk plan
// (auto chunking must not change the layout when resuming).
bool PeekStateChunk(const std::wstring& path, const std::string& urlUtf8, uint64_t size,
                    uint64_t& chunkSize, uint64_t& chunkCount) {
    std::ifstream in(fs::path(path), std::ios::binary);
    if (!in) return false;
    std::string line;
    if (!std::getline(in, line)) return false;
    if (!line.empty() && line.back() == '\r') line.pop_back();
    if (line != kStateMagic) return false;
    bool haveUrl = false, haveSize = false, haveChunk = false, haveCount = false;
    std::string sUrl;
    uint64_t sSize = 0, sChunk = 0, sCount = 0;
    while (std::getline(in, line)) {
        if (!line.empty() && line.back() == '\r') line.pop_back();
        if (line.rfind("url ", 0) == 0) {
            sUrl = line.substr(4);
            haveUrl = true;
        } else if (line.rfind("size ", 0) == 0) {
            haveSize = util::ParseU64(line.substr(5), sSize);
        } else if (line.rfind("chunk ", 0) == 0) {
            haveChunk = util::ParseU64(line.substr(6), sChunk);
        } else if (line.rfind("count ", 0) == 0) {
            haveCount = util::ParseU64(line.substr(6), sCount);
        }
        if (haveUrl && haveSize && haveChunk && haveCount) break;
    }
    if (!haveUrl || !haveSize || !haveChunk || !haveCount) return false;
    if (sUrl != urlUtf8 || sSize != size || sChunk == 0 || sCount == 0) return false;
    if ((size + sChunk - 1) / sChunk != sCount) return false;
    chunkSize = sChunk;
    chunkCount = sCount;
    return true;
}

// Sample a small range to estimate the per-connection speed, then pick a
// chunk size from a ladder. The sample is discarded and not counted as
// progress; failures fall back to 1 MiB.
uint64_t ChooseAutoChunk(const ProbeResult& pr, const DownloadOptions& opt, HttpClient& http,
                         const std::atomic<bool>& cancel) {
    const uint64_t k64 = 64 * 1024;
    const uint64_t size = pr.size;
    const int threads = std::max(1, opt.threads);
    auto clampChunk = [&](uint64_t c) {
        c = std::max<uint64_t>(k64, c);
        c = std::min<uint64_t>(c, 4 * 1024 * 1024);
        return std::min(c, size);
    };

    if (size <= 1024 * 1024) {
        uint64_t c = std::max<uint64_t>(k64, size / (uint64_t)(threads * 2));
        return clampChunk(c);
    }

    uint64_t sample = std::min<uint64_t>(256 * 1024, std::max<uint64_t>(k64, size / 8));
    auto tStart = std::chrono::steady_clock::now();
    uint64_t got = 0;
    std::string err;
    bool ok = http.FetchRange(
        opt.url, 0, sample - 1,
        [&](const char*, size_t n) {
            got += n;
            return true;
        },
        cancel, err, opt.extraHeaders);

    // Measure wall time from request start: WinHTTP may buffer a whole small
    // response and deliver it in one read, so first-byte timing is unreliable.
    double sec =
        std::chrono::duration<double>(std::chrono::steady_clock::now() - tStart).count();
    double bps = (ok && got > 0 && sec > 0.0005) ? (double)got / sec : 0.0;

    uint64_t chunk = 1024 * 1024;
    if (bps > 0) {
        if (bps < 512.0 * 1024)
            chunk = 256 * 1024;
        else if (bps < 2.0 * 1024 * 1024)
            chunk = 512 * 1024;
        else if (bps < 8.0 * 1024 * 1024)
            chunk = 1024 * 1024;
        else if (bps < 32.0 * 1024 * 1024)
            chunk = 2 * 1024 * 1024;
        else
            chunk = 4 * 1024 * 1024;
    }
    uint64_t cap = std::max<uint64_t>(k64, size / (uint64_t)(threads * 2));
    chunk = clampChunk(std::min(chunk, cap));

    char line[320];
    if (bps > 0)
        snprintf(line, sizeof(line), "[TurboGet] Probe: %s sampled at %s, chunk %s (auto)",
                 util::FormatBytes(sample).c_str(), util::FormatSpeed(bps).c_str(),
                 util::FormatBytes(chunk).c_str());
    else
        snprintf(line, sizeof(line),
                 "[TurboGet] Probe: sample failed (%s; got=%llu, sec=%.3f), chunk %s (auto)",
                 err.c_str(), (unsigned long long)got, sec,
                 util::FormatBytes(chunk).c_str());
    PrintLine(line);
    return chunk;
}

bool WriteStateHeader(const std::wstring& path, const std::string& urlUtf8, uint64_t size,
                      uint64_t chunkSize, uint64_t chunkCount, const std::string& etag,
                      const std::string& mtime) {
    std::ostringstream out;
    out << kStateMagic << "\n";
    out << "url " << urlUtf8 << "\n";
    out << "size " << size << "\n";
    out << "chunk " << chunkSize << "\n";
    out << "count " << chunkCount << "\n";
    if (!etag.empty()) out << "etag " << etag << "\n";
    if (!mtime.empty()) out << "mtime " << mtime << "\n";
    return util::WriteFileAtomic(path, out.str());
}

}  // namespace

Downloader::Downloader(HttpClient& http, DownloadOptions opt)
    : http_(http), opt_(std::move(opt)) {}

Downloader::~Downloader() {
    ReleaseReservedName(nameReservation_);
}

DownloadResult Downloader::Run() {
    DownloadResult res;
    EnsureCtrlHandler();
    cancel_.store(false);
    ReleaseReservedName(nameReservation_);
    nameReservation_.clear();
    std::atomic<bool>& abortFlag = cancel_;
    if (opt_.url.rfind(L"ftp://", 0) == 0 || opt_.url.rfind(L"ftps://", 0) == 0)
        return DownloadFtp(opt_, cancel_, &nameReservation_);
    if (LooksLikeHlsUrl(opt_.url)) return DownloadHls(http_, opt_, cancel_);
    if (LooksLikeDashUrl(opt_.url)) return DownloadDash(http_, opt_, cancel_);
    const auto t0 = std::chrono::steady_clock::now();
    auto stamp = [&]() {
        res.seconds = std::chrono::duration<double>(std::chrono::steady_clock::now() - t0).count();
    };

    // ---- Probe -------------------------------------------------------------
    ProbeResult pr = http_.Probe(opt_.url, opt_.extraHeaders);
    if (!pr.ok) {
        res.error = "probe failed: " + pr.error;
        res.exitCode = 5;
        stamp();
        return res;
    }
    {
        std::string line = "[TurboGet] Server: HTTP " + std::to_string(pr.statusCode);
        if (!pr.httpProtocol.empty()) line += " (" + util::W2U8(pr.httpProtocol) + ")";
        line += pr.rangeSupported ? ", ranges supported" : ", ranges not supported";
        if (pr.hasSize)
            line += ", size " + util::FormatBytes(pr.size);
        else
            line += ", size unknown";
        PrintLine(line);
    }
    const std::string ctLower = util::ToLower(util::W2U8(pr.contentType));
    if (ctLower.find("mpegurl") != std::string::npos)
        return DownloadHls(http_, opt_, cancel_);
    if (ctLower.find("dash+xml") != std::string::npos)
        return DownloadDash(http_, opt_, cancel_);

    // ---- Mirror sources ------------------------------------------------------
    // Extra URLs must expose the same byte size with range support; segments
    // are then spread across them (least in-flight requests wins, failures cool
    // down and let peers take over).
    struct MirrorSource {
        std::wstring url;
        std::string label;
        int active = 0;
        int fails = 0;
        uint64_t picks = 0;
        uint64_t bytes = 0;
        uint64_t ranges = 0;
        std::chrono::steady_clock::time_point cooldown{};
    };
    std::vector<MirrorSource> sources;
    std::mutex sourcesMutex;
    if (!opt_.mirrors.empty()) {
        if (pr.rangeSupported && pr.hasSize && pr.size > 0) {
            sources.push_back({opt_.url, SourceLabel(opt_.url)});
            std::set<std::string> seen;
            seen.insert(util::ToLower(util::W2U8(opt_.url)));
            for (const auto& m : opt_.mirrors) {
                if (m.size() > 8192 ||
                    (m.rfind(L"http://", 0) != 0 && m.rfind(L"https://", 0) != 0)) {
                    PrintLine("[TurboGet] Mirror skipped (invalid URL): " + util::W2U8(m));
                    continue;
                }
                if (!seen.insert(util::ToLower(util::W2U8(m))).second) continue;
                ProbeResult mp = http_.Probe(m, opt_.extraHeaders);
                if (!mp.ok || !mp.hasSize || !mp.rangeSupported || mp.size != pr.size) {
                    std::string why = !mp.ok ? mp.error
                                     : !mp.hasSize ? "unknown size"
                                     : !mp.rangeSupported ? "no range support"
                                                          : "size mismatch";
                    PrintLine("[TurboGet] Mirror skipped (" + why + "): " + util::W2U8(m));
                    continue;
                }
                sources.push_back({m, SourceLabel(m)});
                PrintLine("[TurboGet] Mirror: " + SourceLabel(m) + " (" +
                          util::FormatBytes(mp.size) + ")");
            }
        } else {
            PrintLine("[TurboGet] Note: mirrors ignored (server has no range support or size)");
        }
    }

    // Resolve the output name: explicit -o wins, otherwise derive from the
    // response (Content-Disposition > final URL > original URL > Content-Type).
    std::wstring resolvedPath = opt_.outputPath;
    if (resolvedPath.empty()) {
        std::wstring name =
            filename::Choose(opt_.url, pr.finalUrl, pr.contentDisposition, pr.contentType);
        fs::path p = opt_.outputDir.empty() ? fs::path(name) : fs::path(opt_.outputDir) / name;
        if (opt_.autoRename) p = UniquePath(p, &nameReservation_);
        resolvedPath = p.wstring();
        PrintLine("[TurboGet] File: " + util::W2U8(resolvedPath));
    }
    res.outputPath = resolvedPath;
    if (opt_.onOutput) opt_.onOutput(resolvedPath);

    fs::path outPath(resolvedPath);
    const std::wstring statePathW = StatePathOf(resolvedPath);
    std::error_code ec;
    const bool outExists = fs::exists(outPath, ec);

    // ---- Zero-length file ----------------------------------------------------
    if (pr.hasSize && pr.size == 0) {
        if (outExists && !opt_.force) {
            res.error = "output file already exists (use --force to overwrite)";
            res.exitCode = 2;
            stamp();
            return res;
        }
        std::ofstream f(outPath, std::ios::binary | std::ios::trunc);
        if (!f) {
            res.error = "cannot create output file";
            res.exitCode = 1;
            stamp();
            return res;
        }
        f.close();
        fs::remove(fs::path(statePathW), ec);
        std::string hashErr;
        res.sha256Hex = Sha256OfFile(resolvedPath, hashErr);
        res.ok = true;
        res.size = 0;
        stamp();
        return res;
    }

    // ---- Speed limit ---------------------------------------------------------
    RateLimiter limiter(opt_.limitBytesPerSec);
    if (limiter.active()) {
        char buf[160];
        snprintf(buf, sizeof(buf), "[TurboGet] Limit: %s (all connections)",
                 util::FormatSpeed((double)opt_.limitBytesPerSec).c_str());
        PrintLine(buf);
    }

    // ---- Fallback: server ignores Range --------------------------------------
    if (!pr.rangeSupported || !pr.hasSize) {
        PrintLine("[TurboGet] Fallback: byte ranges unavailable; using one connection (no resume).");
        if (outExists && !opt_.force) {
            res.error = "output file already exists (use --force to overwrite)";
            res.exitCode = 2;
            stamp();
            return res;
        }
        fs::remove(fs::path(statePathW), ec);  // stale state is useless in this mode
        std::ofstream file(outPath, std::ios::binary | std::ios::trunc);
        if (!file) {
            res.error = "cannot create output file";
            res.exitCode = 1;
            stamp();
            return res;
        }

        Progress prog(opt_.quiet);
        prog.SetTotal(pr.hasSize ? pr.size : 0);
        std::atomic<uint64_t> written{0};
        std::atomic<bool> reporterStop{false};
        g_cancelPtr = &abortFlag;
        if (opt_.onProgress) opt_.onProgress(0, pr.hasSize ? pr.size : 0);
        std::thread reporter([&]() {
            while (!reporterStop.load()) {
                prog.Tick(written.load());
                if (opt_.onProgress) opt_.onProgress(written.load(), pr.hasSize ? pr.size : 0);
                std::this_thread::sleep_for(std::chrono::milliseconds(100));
            }
        });

        std::string err;
        bool ok = http_.FetchStream(
            opt_.url,
            [&](const char* data, size_t n) -> bool {
                file.write(data, (std::streamsize)n);
                if (!file) return false;
                written.fetch_add(n);
                limiter.Consume(n, abortFlag);
                return true;
            },
            abortFlag, err, opt_.extraHeaders);

        reporterStop.store(true);
        reporter.join();
        file.flush();
        file.close();
        g_cancelPtr = nullptr;
        prog.Finish(written.load());
        if (opt_.onProgress) opt_.onProgress(written.load(), pr.hasSize ? pr.size : 0);

        if (!ok) {
            if (abortFlag.load()) {
                res.error = "interrupted; partial file kept (this mode cannot resume)";
                res.cancelled = true;
                res.exitCode = 130;
            } else {
                res.error = "download failed: " + err;
                res.exitCode = 5;
            }
            stamp();
            return res;
        }
        if (pr.hasSize && written.load() != pr.size) {
            res.error = "size mismatch: expected " + std::to_string(pr.size) + " bytes, got " +
                        std::to_string(written.load());
            res.exitCode = 5;
            stamp();
            return res;
        }
        std::string hashErr;
        res.sha256Hex = Sha256OfFile(resolvedPath, hashErr);
        res.ok = true;
        res.size = written.load();
        stamp();
        return res;
    }

    // ---- Segmented download ---------------------------------------------------
    const uint64_t size = pr.size;
    uint64_t chunkSize = opt_.chunkSize;
    if (chunkSize == 0) {
        uint64_t stChunk = 0, stCount = 0;
        if (!opt_.force && PeekStateChunk(statePathW, opt_.urlUtf8, size, stChunk, stCount)) {
            chunkSize = stChunk;
            PrintLine("[TurboGet] Resume: keeping chunk " + util::FormatBytes(chunkSize));
        } else {
            chunkSize = ChooseAutoChunk(pr, opt_, http_, cancel_);
        }
    }
    if (chunkSize == 0) chunkSize = 1024 * 1024;
    const uint64_t chunkCount = (size + chunkSize - 1) / chunkSize;

    StateData st = ReadState(statePathW, opt_.urlUtf8, size, chunkSize, chunkCount);
    if (st.status == StateStatus::Mismatch && !opt_.force) {
        res.error = st.error + " (use --force to restart from scratch)";
        res.exitCode = 2;
        stamp();
        return res;
    }
    if (st.status == StateStatus::None && outExists && !opt_.force) {
        res.error = "output file already exists (use --force to overwrite)";
        res.exitCode = 2;
        stamp();
        return res;
    }
    if (st.status == StateStatus::Corrupt) {
        PrintLine("[TurboGet] Note: unusable .tgstate file found, restarting from scratch.");
    }
    if (st.status == StateStatus::Valid && !outExists) {
        PrintLine("[TurboGet] Note: previous partial data missing, restarting from scratch.");
    }

    // Safe resume: the state file records the ETag / Last-Modified seen when
    // the download started. If the current probe disagrees, the resource was
    // replaced and mixing old bytes with new would corrupt the result.
    std::wstring ifRange;
    const std::string prEtagU8 = util::W2U8(pr.etag);
    const std::string prMtimeU8 = util::W2U8(pr.lastModified);
    if (st.status == StateStatus::Valid && outExists && !opt_.force) {
        bool changed = false;
        if (!st.etag.empty() && !prEtagU8.empty())
            changed = st.etag != prEtagU8;
        else if (!st.mtime.empty() && !prMtimeU8.empty())
            changed = st.mtime != prMtimeU8;
        if (changed) {
            res.error =
                "remote file changed since the partial download (ETag/Last-Modified mismatch); "
                "use --force to restart from scratch";
            res.exitCode = 2;
            stamp();
            return res;
        }
        if (!st.etag.empty())
            ifRange = util::U82W(st.etag);
        else if (!st.mtime.empty())
            ifRange = util::U82W(st.mtime);
        if (!ifRange.empty())
            PrintLine("[TurboGet] Resume: sending If-Range (" +
                      (st.etag.empty() ? std::string("Last-Modified") : std::string("ETag")) + ")");
    }

    bool fresh = opt_.force || st.status != StateStatus::Valid || !outExists;

    if (fresh) {
        fs::remove(fs::path(statePathW), ec);
        std::ofstream f(outPath, std::ios::binary | std::ios::trunc);
        if (!f) {
            res.error = "cannot create output file";
            res.exitCode = 1;
            stamp();
            return res;
        }
        f.close();
        fs::resize_file(outPath, size, ec);
        if (ec) {
            res.error = "cannot preallocate output file";
            res.exitCode = 1;
            stamp();
            return res;
        }
        if (!WriteStateHeader(statePathW, opt_.urlUtf8, size, chunkSize, chunkCount, prEtagU8,
                              prMtimeU8)) {
            res.error = "cannot write resume state file";
            res.exitCode = 1;
            stamp();
            return res;
        }
        st.done.clear();
    } else {
        auto cur = fs::file_size(outPath, ec);
        if (ec || cur != size) {
            fs::resize_file(outPath, size, ec);
            if (ec) {
                res.error = "cannot prepare output file";
                res.exitCode = 1;
                stamp();
                return res;
            }
        }
    }

    std::vector<char> doneFlag((size_t)chunkCount, 0);
    uint64_t doneChunks = 0;
    uint64_t doneBytes = 0;
    for (uint64_t idx : st.done) {
        if (idx < chunkCount && !doneFlag[(size_t)idx]) {
            doneFlag[(size_t)idx] = 1;
            ++doneChunks;
            uint64_t start = idx * chunkSize;
            doneBytes += std::min(chunkSize, size - start);
        }
    }

    // Work items are byte ranges, not whole chunks: a worker that runs out of
    // queued work can split its range in half and hand the tail to a peer, so
    // the last chunk is no longer downloaded by a single connection.
    struct SubTask {
        uint64_t chunk = 0;
        uint64_t start = 0;
        uint64_t end = 0;
    };
    std::deque<SubTask> queue;
    std::vector<uint64_t> chunkRemain((size_t)chunkCount, 0);
    for (uint64_t i = 0; i < chunkCount; ++i)
        if (!doneFlag[(size_t)i]) {
            uint64_t s = i * chunkSize;
            uint64_t e = std::min(s + chunkSize, size) - 1;
            queue.push_back({i, s, e});
            chunkRemain[(size_t)i] = e - s + 1;
        }

    const bool adaptive = opt_.threadsMin > 0 && opt_.threadsMax >= opt_.threadsMin;
    const int minWorkers =
        adaptive ? std::max(1, std::min(32, opt_.threadsMin)) : std::max(1, opt_.threads);
    const int maxWorkers =
        adaptive ? std::max(minWorkers, std::min(32, opt_.threadsMax)) : minWorkers;
    int workers = (int)std::min<uint64_t>((uint64_t)minWorkers,
                                          std::max<uint64_t>(1, (uint64_t)queue.size()));
    {
        char buf[256];
        if (adaptive)
            snprintf(buf, sizeof(buf),
                     "[TurboGet] Plan: %llu chunks x %s, adaptive %d-%d connections",
                     (unsigned long long)chunkCount, util::FormatBytes(chunkSize).c_str(),
                     minWorkers, maxWorkers);
        else
            snprintf(buf, sizeof(buf), "[TurboGet] Plan: %llu chunks x %s, %d connections",
                     (unsigned long long)chunkCount, util::FormatBytes(chunkSize).c_str(),
                     workers);
        PrintLine(buf);
    }
    if (sources.size() > 1) {
        PrintLine("[TurboGet] Sources: " + std::to_string(sources.size()) +
                  " active (primary + " + std::to_string(sources.size() - 1) + " mirrors)");
    }
    if (doneChunks > 0) {
        char buf[256];
        snprintf(buf, sizeof(buf), "[TurboGet] Resume: %llu/%llu chunks already complete (%s)",
                 (unsigned long long)doneChunks, (unsigned long long)chunkCount,
                 util::FormatBytes(doneBytes).c_str());
        PrintLine(buf);
    }

    std::ofstream stateOut(fs::path(statePathW), std::ios::binary | std::ios::app);
    if (!stateOut) {
        res.error = "cannot open resume state file for appending";
        res.exitCode = 1;
        stamp();
        return res;
    }

    std::atomic<bool> fatalFlag{false};
    std::mutex fatalMutex;
    std::string fatalMsg;
    auto setFatal = [&](std::string msg) {
        std::lock_guard<std::mutex> lk(fatalMutex);
        if (!fatalFlag.exchange(true)) fatalMsg = std::move(msg);
    };

    std::mutex queueMutex;
    std::mutex stateMutex;
    std::atomic<uint64_t> bytesDone{doneBytes};
    std::atomic<uint64_t> chunksDone{doneChunks};
    std::atomic<uint64_t> splits{0};
    std::atomic<uint64_t> errorBumps{0};
    std::atomic<int> targetWorkers{workers};
    std::atomic<int> peakWorkers{workers};

    auto acquireSource = [&]() -> int {
        std::lock_guard<std::mutex> lk(sourcesMutex);
        auto now = std::chrono::steady_clock::now();
        int best = -1;
        for (int i = 0; i < (int)sources.size(); ++i) {
            if (sources[(size_t)i].cooldown > now) continue;
            if (best < 0 || sources[(size_t)i].active < sources[(size_t)best].active ||
                (sources[(size_t)i].active == sources[(size_t)best].active &&
                 sources[(size_t)i].picks < sources[(size_t)best].picks))
                best = i;
        }
        if (best < 0) {  // all cooling down: use the one that recovers first
            best = 0;
            for (int i = 1; i < (int)sources.size(); ++i)
                if (sources[(size_t)i].cooldown < sources[(size_t)best].cooldown) best = i;
        }
        sources[(size_t)best].active++;
        sources[(size_t)best].picks++;
        return best;
    };
    auto releaseSource = [&](int idx, bool ok, uint64_t nbytes) {
        std::lock_guard<std::mutex> lk(sourcesMutex);
        MirrorSource& s = sources[(size_t)idx];
        if (s.active > 0) s.active--;
        s.bytes += nbytes;
        if (ok) {
            s.ranges++;
            s.fails = 0;
        } else {
            s.fails++;
            s.cooldown = std::chrono::steady_clock::now() + std::chrono::seconds(3);
        }
    };

    g_cancelPtr = &abortFlag;

    auto worker = [&](int id) {
        std::fstream file(outPath, std::ios::in | std::ios::out | std::ios::binary);
        if (!file) {
            setFatal("cannot open output file for writing");
            return;
        }
        for (;;) {
            if (abortFlag.load() || fatalFlag.load()) return;
            if (id >= targetWorkers.load()) return;  // retired by the supervisor
            SubTask task;
            bool have = false;
            {
                std::lock_guard<std::mutex> lk(queueMutex);
                if (!queue.empty()) {
                    task = queue.front();
                    queue.pop_front();
                    have = true;
                    // Queue ran dry and this range is wide: split it so an
                    // idle peer can work on the tail (dynamic subdivision).
                    uint64_t len = task.end - task.start + 1;
                    if (queue.empty() && len >= 1024 * 1024) {
                        uint64_t mid = task.start + len / 2;
                        queue.push_back({task.chunk, mid, task.end});
                        task.end = mid - 1;
                        splits.fetch_add(1);
                    }
                }
            }
            if (!have) return;
            const uint64_t start = task.start;
            const uint64_t end = task.end;

            bool chunkOk = false;
            bool permanent = false;
            int retryAfterMs = 0;
            std::string lastErr = "unknown error";
            for (int attempt = 0; attempt <= opt_.retries; ++attempt) {
                if (abortFlag.load() || fatalFlag.load()) return;
                if (attempt > 0) {
                    int delayMs = retryAfterMs > 0 ? retryAfterMs : (300 << std::min(attempt - 1, 4));
                    retryAfterMs = 0;
                    for (int ms = 0; ms < delayMs; ms += 50) {
                        if (abortFlag.load() || fatalFlag.load()) return;
                        std::this_thread::sleep_for(std::chrono::milliseconds(50));
                    }
                }
                uint64_t written = 0;
                bool writeFailed = false;
                std::string err;
                int retryAfter = 0;
                int srcIdx = -1;
                std::wstring fetchUrl = opt_.url;
                std::wstring fetchIfRange = ifRange;
                if (!sources.empty()) {
                    srcIdx = acquireSource();
                    fetchUrl = sources[(size_t)srcIdx].url;
                    // If-Range uses the primary's validator; a mirror with a
                    // different ETag would answer 200 and abort the resume.
                    if (srcIdx != 0) fetchIfRange.clear();
                }
                bool ok = http_.FetchRange(
                    fetchUrl, start, end,
                    [&](const char* data, size_t n) -> bool {
                        file.seekp((std::streamoff)(start + written));
                        if (!file) {
                            writeFailed = true;
                            return false;
                        }
                        file.write(data, (std::streamsize)n);
                        if (!file) {
                            writeFailed = true;
                            return false;
                        }
                        written += n;
                        bytesDone.fetch_add(n);
                        limiter.Consume(n, abortFlag);
                        return true;
                    },
                    abortFlag, err, opt_.extraHeaders, &retryAfter, fetchIfRange);
                if (srcIdx >= 0) releaseSource(srcIdx, ok, ok ? written : 0);
                if (ok) {
                    chunkOk = true;
                    break;
                }
                if (written > 0) bytesDone.fetch_sub(written);
                errorBumps.fetch_add(1);
                lastErr = err;
                if (err.find("remote file changed") != std::string::npos) {
                    setFatal("remote file changed during the download; use --force to restart");
                    return;
                }
                if (writeFailed) {
                    setFatal("local write error: " + err);
                    return;
                }
                if (abortFlag.load() || fatalFlag.load()) return;
                int status = HttpStatusFromError(err);
                if (status == 429 && retryAfter > 0)
                    retryAfterMs = std::min(retryAfter, 60) * 1000;
                if (status >= 400 && status < 500 && status != 408 && status != 429) {
                    permanent = true;  // client errors won't succeed by retrying
                    break;
                }
            }
            if (!chunkOk) {
                if (abortFlag.load() || fatalFlag.load()) return;
                if (permanent)
                    setFatal(lastErr);
                else
                    setFatal("chunk " + std::to_string(task.chunk) + " failed after " +
                             std::to_string(opt_.retries) + " retries: " + lastErr);
                return;
            }
            file.flush();
            if (!file) {
                setFatal("failed to flush output file");
                return;
            }
            {
                std::lock_guard<std::mutex> lk(stateMutex);
                uint64_t expect = end - start + 1;
                uint64_t& remain = chunkRemain[(size_t)task.chunk];
                remain = remain >= expect ? remain - expect : 0;
                if (remain == 0) {
                    // Whole chunk covered (possibly by several split ranges).
                    stateOut << 'c' << task.chunk << ";\n";
                    stateOut.flush();
                    if (!stateOut) {
                        setFatal("failed to persist resume state");
                        return;
                    }
                    chunksDone.fetch_add(1);
                }
            }
        }
    };

    Progress prog(opt_.quiet);
    prog.SetTotal(size);
    if (opt_.onProgress) opt_.onProgress(doneBytes, size);

    std::atomic<int> running{0};
    std::vector<std::thread> pool;
    pool.reserve((size_t)maxWorkers);
    std::mutex poolMutex;
    int nextWorkerId = 0;
    auto spawnWorker = [&]() {
        std::lock_guard<std::mutex> lk(poolMutex);
        const int id = nextWorkerId++;
        running.fetch_add(1);
        pool.emplace_back([&, id]() {
            worker(id);
            running.fetch_sub(1);
        });
    };
    for (int i = 0; i < workers; ++i) spawnWorker();

    std::atomic<bool> supervisorDone{!adaptive};
    std::thread supervisor;
    if (adaptive) {
        supervisor = std::thread([&]() {
            using clock = std::chrono::steady_clock;
            auto windowStart = clock::now();
            auto lastChange = windowStart - std::chrono::seconds(30);
            auto probeStart = windowStart;
            uint64_t lastBytes = bytesDone.load();
            double prevSpeed = 0.0;
            double speedBeforeProbe = 0.0;
            bool warm = true;
            bool probing = false;   // one extra connection is being evaluated
            bool frozen = false;    // no headroom: stop growing
            auto retireOne = [&](const char* reason) {
                if (targetWorkers.load() <= minWorkers) return;
                targetWorkers.fetch_sub(1);
                char buf[192];
                snprintf(buf, sizeof(buf), "[TurboGet] Adaptive: -1 connection (%d, %s)",
                         targetWorkers.load(), reason);
                PrintLine(buf);
            };
            for (;;) {
                for (int i = 0; i < 15; ++i) {
                    if (abortFlag.load() || fatalFlag.load()) {
                        supervisorDone.store(true);
                        return;
                    }
                    std::this_thread::sleep_for(std::chrono::milliseconds(100));
                }
                bool queueEmpty;
                {
                    std::lock_guard<std::mutex> lk(queueMutex);
                    queueEmpty = queue.empty();
                }
                if (queueEmpty && running.load() == 0) {
                    supervisorDone.store(true);
                    return;
                }
                auto now = clock::now();
                const double dt = std::chrono::duration<double>(now - windowStart).count();
                if (dt <= 0.0) continue;
                const uint64_t cur = bytesDone.load();
                const double speed = (double)(cur - lastBytes) / dt;
                lastBytes = cur;
                windowStart = now;
                if (warm) {
                    warm = false;
                    prevSpeed = speed;
                    continue;
                }
                const uint64_t errors = errorBumps.exchange(0);
                if (errors > 0 && targetWorkers.load() > minWorkers) {
                    probing = false;
                    lastChange = now;
                    retireOne("errors");
                } else if (probing && now - probeStart >= std::chrono::seconds(3)) {
                    // Evaluate the extra connection: keep it only if it bought
                    // at least ~12% more throughput, otherwise back off and
                    // stop probing (the server/link has no headroom).
                    probing = false;
                    lastChange = now;
                    if (speed >= speedBeforeProbe * 1.12) {
                        // keep it; another probe may follow later
                    } else {
                        frozen = true;
                        retireOne("no gain");
                    }
                } else if (!probing && !frozen && targetWorkers.load() < maxWorkers &&
                           !queueEmpty && now - lastChange > std::chrono::milliseconds(2500)) {
                    speedBeforeProbe = speed;
                    probing = true;
                    probeStart = now;
                    lastChange = now;
                    const int next = targetWorkers.fetch_add(1) + 1;
                    if (next > peakWorkers.load()) peakWorkers.store(next);
                    spawnWorker();
                    char buf[192];
                    snprintf(buf, sizeof(buf),
                             "[TurboGet] Adaptive: +1 connection (%d, %s)", next,
                             util::FormatSpeed(speed).c_str());
                    PrintLine(buf);
                } else if (!probing && targetWorkers.load() > minWorkers &&
                           speed < prevSpeed * 0.5 && prevSpeed > 0) {
                    lastChange = now;
                    retireOne("speed drop");
                }
                prevSpeed = speed;
            }
        });
    }

    while (running.load() > 0 || !supervisorDone.load()) {
        prog.Tick(bytesDone.load());
        if (opt_.onProgress) opt_.onProgress(bytesDone.load(), size);
        std::this_thread::sleep_for(std::chrono::milliseconds(100));
    }
    if (supervisor.joinable()) supervisor.join();
    for (auto& th : pool) th.join();
    g_cancelPtr = nullptr;
    if (adaptive) {
        char buf[192];
        snprintf(buf, sizeof(buf),
                 "[TurboGet] Adaptive connections: %d -> %d (peak %d)", workers,
                 targetWorkers.load(), peakWorkers.load());
        PrintLine(buf);
    }
    prog.Finish(bytesDone.load());
    if (opt_.onProgress) opt_.onProgress(bytesDone.load(), size);
    if (splits.load() > 0) {
        char buf[128];
        snprintf(buf, sizeof(buf), "[TurboGet] Dynamic split: +%llu parallel ranges",
                 (unsigned long long)splits.load());
        PrintLine(buf);
    }

    stateOut.flush();
    stateOut.close();

    if (sources.size() > 1) {
        std::lock_guard<std::mutex> lk(sourcesMutex);
        std::string line = "[TurboGet] Source stats:";
        for (const auto& s : sources) {
            line += " " + s.label + " " + std::to_string(s.ranges) + "r/" +
                    util::FormatBytes(s.bytes);
            if (s.fails > 0) line += "(fail " + std::to_string(s.fails) + ")";
            line += ";";
        }
        PrintLine(line);
    }

    if (fatalFlag.load()) {
        std::string msg;
        {
            std::lock_guard<std::mutex> lk(fatalMutex);
            msg = fatalMsg;
        }
        res.error = "download failed: " + msg + " (re-run the same command to resume)";
        res.exitCode = 5;
        stamp();
        return res;
    }
    if (abortFlag.load()) {
        res.error = "interrupted; re-run the same command to resume";
        res.cancelled = true;
        res.exitCode = 130;
        res.size = bytesDone.load();
        stamp();
        return res;
    }
    if (chunksDone.load() < chunkCount) {
        res.error = "incomplete download";
        res.exitCode = 5;
        stamp();
        return res;
    }

    auto finalSize = fs::file_size(outPath, ec);
    if (ec || finalSize != size) {
        res.error = "final size check failed";
        res.exitCode = 5;
        stamp();
        return res;
    }
    fs::remove(fs::path(statePathW), ec);

    std::string hashErr;
    res.sha256Hex = Sha256OfFile(resolvedPath, hashErr);
    if (res.sha256Hex.empty()) PrintLine("[TurboGet] Warning: SHA-256 unavailable: " + hashErr);
    res.ok = true;
    res.size = size;
    stamp();
    return res;
}

void PrintLine(const std::string& line) {
    std::cout << line << "\n";
    std::cout.flush();
}

bool ShutdownRequested() { return g_shutdown.load(); }

}  // namespace tg
