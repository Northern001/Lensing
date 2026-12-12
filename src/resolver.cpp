#include "resolver.h"

#include <windows.h>

#include <chrono>
#include <cstdio>
#include <filesystem>
#include <fstream>
#include <vector>

#include "util.h"
#include "version.h"

namespace fs = std::filesystem;

namespace tg {
namespace resolver {
namespace {

std::wstring ExeDir() {
    wchar_t buf[MAX_PATH];
    DWORD n = GetModuleFileNameW(nullptr, buf, MAX_PATH);
    if (n == 0 || n >= MAX_PATH) return fs::current_path().wstring();
    return fs::path(std::wstring(buf, n)).parent_path().wstring();
}

std::wstring QuoteArg(const std::wstring& s) {
    std::wstring out = L"\"";
    for (wchar_t c : s) {
        if (c == L'"') out += L'\\';
        out += c;
    }
    out += L'"';
    return out;
}

std::string JsonEscape(const std::string& s) {
    std::string out;
    out.reserve(s.size() + 8);
    for (unsigned char c : s) {
        switch (c) {
            case '"': out += "\\\""; break;
            case '\\': out += "\\\\"; break;
            case '\b': out += "\\b"; break;
            case '\f': out += "\\f"; break;
            case '\n': out += "\\n"; break;
            case '\r': out += "\\r"; break;
            case '\t': out += "\\t"; break;
            default:
                if (c < 0x20) {
                    char buf[8];
                    snprintf(buf, sizeof(buf), "\\u%04x", c);
                    out += buf;
                } else {
                    out += (char)c;
                }
        }
    }
    return out;
}

std::string TrimLine(std::string s) {
    while (!s.empty() && (s.back() == '\r' || s.back() == ' ' || s.back() == '\t')) s.pop_back();
    size_t i = 0;
    while (i < s.size() && (s[i] == ' ' || s[i] == '\t')) ++i;
    if (i) s.erase(0, i);
    return s;
}

std::vector<std::string> SplitTabs(const std::string& s) {
    std::vector<std::string> out;
    size_t p = 0;
    while (true) {
        size_t t = s.find('\t', p);
        if (t == std::string::npos) {
            out.push_back(s.substr(p));
            break;
        }
        out.push_back(s.substr(p, t - p));
        p = t + 1;
    }
    return out;
}

bool IsDownloadUrl(const std::string& u) {
    std::string lower;
    lower.reserve(u.size());
    for (char c : u) lower += (char)tolower((unsigned char)c);
    return lower.rfind("http://", 0) == 0 || lower.rfind("https://", 0) == 0 ||
           lower.rfind("ftp://", 0) == 0 || lower.rfind("ftps://", 0) == 0;
}

}  // namespace

std::string DefaultCommand() {
    const std::wstring dir = ExeDir();
    std::error_code ec;

    const std::wstring exe = dir + L"\\resolvers\\resolve.exe";
    if (fs::is_regular_file(fs::path(exe), ec)) return util::W2U8(QuoteArg(exe));

    const std::wstring py = dir + L"\\resolvers\\resolve.py";
    if (!fs::is_regular_file(fs::path(py), ec)) return "";

    wchar_t found[MAX_PATH];
    if (SearchPathW(nullptr, L"py.exe", nullptr, MAX_PATH, found, nullptr) > 0) {
        return "py -3 " + util::W2U8(QuoteArg(py));
    }
    if (SearchPathW(nullptr, L"python.exe", nullptr, MAX_PATH, found, nullptr) > 0) {
        return "python " + util::W2U8(QuoteArg(py));
    }
    return "";
}

Result Run(const std::string& url, const Options& opt) {
    Result r;
    std::wstring command = opt.command.empty() ? util::U82W(DefaultCommand()) : util::U82W(opt.command);
    if (command.empty()) {
        r.error =
            "未配置网盘解析器：把 resolvers\\resolve.exe 放到程序目录，或用 --resolver "
            "\"py path\\resolve.py\" 指定";
        return r;
    }

    wchar_t tmp[MAX_PATH];
    DWORD tn = GetTempPathW(MAX_PATH, tmp);
    fs::path tempDir = (tn > 0 && tn < MAX_PATH) ? fs::path(std::wstring(tmp, tn)) : fs::temp_directory_path();
    fs::path input = tempDir / ("Lensing-resolve-" + std::to_string(GetCurrentProcessId()) + "-" +
                                std::to_string((unsigned long long)GetTickCount64()) + ".json");
    {
        std::ofstream out(input, std::ios::binary | std::ios::trunc);
        if (!out) {
            r.error = "无法写入解析器输入文件";
            return r;
        }
        out << "{\n"
            << "  \"url\": \"" << JsonEscape(url) << "\",\n"
            << "  \"cookie\": \"" << JsonEscape(opt.cookie) << "\",\n"
            << "  \"password\": \"" << JsonEscape(opt.password) << "\",\n"
            << "  \"userAgent\": \"Lensing/" << JsonEscape(std::string(kVersion)) << "\"\n"
            << "}\n";
    }

    SECURITY_ATTRIBUTES sa{};
    sa.nLength = sizeof(sa);
    sa.bInheritHandle = TRUE;
    HANDLE rd = nullptr, wr = nullptr;
    if (!CreatePipe(&rd, &wr, &sa, 0)) {
        fs::remove(input);
        r.error = "无法创建解析器管道";
        return r;
    }
    SetHandleInformation(rd, HANDLE_FLAG_INHERIT, 0);
    HANDLE nul = CreateFileW(L"NUL", GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, &sa,
                             OPEN_EXISTING, 0, nullptr);

    std::wstring cmdline = command + L" " + QuoteArg(input.wstring());
    std::vector<wchar_t> buf(cmdline.begin(), cmdline.end());
    buf.push_back(L'\0');

    STARTUPINFOW si{};
    si.cb = sizeof(si);
    si.dwFlags = STARTF_USESTDHANDLES;
    si.hStdOutput = wr;
    si.hStdError = (nul != INVALID_HANDLE_VALUE) ? nul : wr;
    si.hStdInput = (nul != INVALID_HANDLE_VALUE) ? nul : wr;
    PROCESS_INFORMATION pi{};
    BOOL started = CreateProcessW(nullptr, buf.data(), nullptr, nullptr, TRUE, CREATE_NO_WINDOW,
                                  nullptr, nullptr, &si, &pi);
    CloseHandle(wr);
    if (nul != INVALID_HANDLE_VALUE) CloseHandle(nul);
    if (!started) {
        CloseHandle(rd);
        fs::remove(input);
        r.error = "解析器启动失败 (win32 " + std::to_string(GetLastError()) + ")";
        return r;
    }

    std::string output;
    bool timedOut = false;
    bool tooLarge = false;
    auto start = std::chrono::steady_clock::now();
    for (;;) {
        DWORD avail = 0;
        if (PeekNamedPipe(rd, nullptr, 0, nullptr, &avail, nullptr) && avail > 0) {
            char chunk[4096];
            DWORD want = avail < (DWORD)sizeof(chunk) ? avail : (DWORD)sizeof(chunk);
            DWORD got = 0;
            if (ReadFile(rd, chunk, want, &got, nullptr) && got > 0) {
                output.append(chunk, got);
                if (output.size() > 4u * 1024 * 1024) {
                    tooLarge = true;
                    break;
                }
            }
        }
        DWORD w = WaitForSingleObject(pi.hProcess, 50);
        if (w == WAIT_OBJECT_0) {
            // Drain what is still buffered after the process exited.
            while (PeekNamedPipe(rd, nullptr, 0, nullptr, &avail, nullptr) && avail > 0) {
                char chunk[4096];
                DWORD want = avail < (DWORD)sizeof(chunk) ? avail : (DWORD)sizeof(chunk);
                DWORD got = 0;
                if (!ReadFile(rd, chunk, want, &got, nullptr) || got == 0) break;
                output.append(chunk, got);
                if (output.size() > 4u * 1024 * 1024) {
                    tooLarge = true;
                    break;
                }
            }
            break;
        }
        auto elapsed = std::chrono::duration_cast<std::chrono::milliseconds>(
                           std::chrono::steady_clock::now() - start)
                           .count();
        if (elapsed > 120000) {
            TerminateProcess(pi.hProcess, 1);
            WaitForSingleObject(pi.hProcess, 2000);
            timedOut = true;
            break;
        }
    }
    CloseHandle(rd);
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    fs::remove(input);

    if (timedOut) {
        r.error = "解析器超时（120 秒）";
        return r;
    }
    if (tooLarge) {
        r.error = "解析器输出过大（>4 MiB）";
        return r;
    }

    std::vector<std::string> lines;
    size_t p = 0;
    while (p <= output.size()) {
        size_t eol = output.find('\n', p);
        std::string line = output.substr(p, eol == std::string::npos ? std::string::npos : eol - p);
        if (eol == std::string::npos) {
            lines.push_back(line);
            break;
        }
        lines.push_back(line);
        p = eol + 1;
    }
    size_t first = 0;
    while (first < lines.size() && TrimLine(lines[first]).empty()) ++first;
    if (first >= lines.size()) {
        r.error = "解析器没有输出";
        return r;
    }
    std::string head = TrimLine(lines[first]);
    if (head.size() >= 3 && (unsigned char)head[0] == 0xEF && (unsigned char)head[1] == 0xBB &&
        (unsigned char)head[2] == 0xBF) {
        head = TrimLine(head.substr(3));
    }
    if (head == "UNHANDLED") {
        r.handled = false;
        return r;
    }
    if (head.rfind("ERROR", 0) == 0) {
        std::string msg = head.substr(5);
        r.error = TrimLine(msg);
        if (r.error.empty()) r.error = "解析器返回错误";
        return r;
    }
    if (head != "OK") {
        r.error = "解析器协议错误: " + head;
        return r;
    }
    r.handled = true;
    for (size_t i = first + 1; i < lines.size(); ++i) {
        std::string line = TrimLine(lines[i]);
        if (line.empty()) continue;
        auto f = SplitTabs(line);
        if (f.empty()) continue;
        if (f[0] == "NOTE") {
            if (f.size() >= 2) r.note = f[1];
            continue;
        }
        if (f[0] != "FILE") continue;
        if (f.size() < 2) {
            r.error = "FILE 行缺少 URL";
            r.files.clear();
            return r;
        }
        if (r.files.size() >= 500) {
            r.error = "解析器返回文件过多（>500）";
            r.files.clear();
            return r;
        }
        File file;
        file.url = f[1];
        if (!IsDownloadUrl(file.url)) {
            r.error = "解析器返回了不支持的 URL: " + file.url;
            r.files.clear();
            return r;
        }
        if (f.size() > 2) file.filename = f[2];
        if (f.size() > 3 && !f[3].empty()) file.size = strtoull(f[3].c_str(), nullptr, 10);
        if (f.size() > 4) file.referer = f[4];
        if (f.size() > 5) file.cookie = f[5];
        if (f.size() > 6) file.userAgent = f[6];
        r.files.push_back(std::move(file));
    }
    if (r.files.empty()) {
        r.error = "解析器没有返回文件";
        return r;
    }
    return r;
}

}  // namespace resolver
}  // namespace tg
