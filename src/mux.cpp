#include "mux.h"

#include <windows.h>

#include <cstdio>
#include <filesystem>
#include <vector>

#include "util.h"

namespace fs = std::filesystem;

namespace tg {

namespace {

bool FileExists(const std::wstring& p) {
    std::error_code ec;
    return fs::is_regular_file(p, ec);
}

std::wstring EnvDir() {
    wchar_t buf[MAX_PATH];
    DWORD n = GetEnvironmentVariableW(L"LOCALAPPDATA", buf, MAX_PATH);
    if (n == 0 || n >= MAX_PATH) return L"";
    return std::wstring(buf, n);
}

void AppendQuoted(std::wstring& cmd, const std::wstring& arg) {
    cmd.push_back(L'"');
    for (wchar_t c : arg) {
        if (c == L'"') cmd.push_back(L'\\');
        cmd.push_back(c);
    }
    cmd.push_back(L'"');
    cmd.push_back(L' ');
}

std::wstring ReadLogTail(const std::wstring& path) {
    HANDLE h = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
                           OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return L"";
    LARGE_INTEGER size{};
    std::string data;
    if (GetFileSizeEx(h, &size) && size.QuadPart > 0) {
        LONGLONG start = size.QuadPart > 4096 ? size.QuadPart - 4096 : 0;
        LARGE_INTEGER pos{};
        pos.QuadPart = start;
        SetFilePointerEx(h, pos, nullptr, FILE_BEGIN);
        data.resize((size_t)(size.QuadPart - start));
        DWORD got = 0;
        ReadFile(h, data.data(), (DWORD)data.size(), &got, nullptr);
        data.resize(got);
    }
    CloseHandle(h);
    while (!data.empty() && (data.back() == '\n' || data.back() == '\r' || data.back() == ' '))
        data.pop_back();
    return util::U82W(data);
}

}  // namespace

std::wstring FindFfmpeg() {
    wchar_t buf[MAX_PATH];
    DWORD n = GetEnvironmentVariableW(L"LENSING_FFMPEG", buf, MAX_PATH);
    if (n == 0) n = GetEnvironmentVariableW(L"TURBOGET_FFMPEG", buf, MAX_PATH);  // 1.0.x
    if (n > 0 && n < MAX_PATH) {
        std::wstring v(buf, n);
        std::error_code ec;
        if (fs::is_directory(v, ec)) v = (fs::path(v) / L"ffmpeg.exe").wstring();
        if (FileExists(v)) return v;
    }

    wchar_t found[MAX_PATH];
    if (SearchPathW(nullptr, L"ffmpeg.exe", nullptr, MAX_PATH, found, nullptr) > 0)
        return std::wstring(found);

    std::vector<std::wstring> candidates;
    std::wstring local = EnvDir();
    if (!local.empty())
        candidates.push_back(local + L"\\Microsoft\\WinGet\\Links\\ffmpeg.exe");
    candidates.push_back(L"C:\\ffmpeg\\bin\\ffmpeg.exe");
    candidates.push_back(L"D:\\Tools\\ffmpeg\\bin\\ffmpeg.exe");
    candidates.push_back(L"D:\\Programs\\ffmpeg\\bin\\ffmpeg.exe");
    for (const auto& c : candidates)
        if (FileExists(c)) return c;
    return L"";
}

bool MuxAv(const std::wstring& video, const std::wstring& audio, const std::wstring& out,
           std::wstring& err, std::atomic<bool>* cancel) {
    if (!FileExists(video)) {
        err = L"video file missing";
        return false;
    }
    if (!FileExists(audio)) {
        err = L"audio file missing";
        return false;
    }
    std::wstring ff = FindFfmpeg();
    if (ff.empty()) {
        err = L"ffmpeg not found";
        return false;
    }

    const std::wstring logPath = out + L".ffmpeg.log";
    std::error_code ec;
    fs::remove(logPath, ec);

    SECURITY_ATTRIBUTES sa{};
    sa.nLength = sizeof(sa);
    sa.bInheritHandle = TRUE;
    HANDLE nul = CreateFileW(L"NUL", GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, &sa,
                             OPEN_EXISTING, 0, nullptr);
    HANDLE log = CreateFileW(logPath.c_str(), GENERIC_WRITE, FILE_SHARE_READ, &sa, CREATE_ALWAYS,
                             FILE_ATTRIBUTE_TEMPORARY, nullptr);
    if (log == INVALID_HANDLE_VALUE) {
        if (nul != INVALID_HANDLE_VALUE) CloseHandle(nul);
        err = L"cannot create ffmpeg log file";
        return false;
    }

    std::wstring cmd;
    AppendQuoted(cmd, ff);
    cmd += L"-hide_banner -nostdin -loglevel error -y ";
    cmd += L"-i ";
    AppendQuoted(cmd, video);
    cmd += L"-i ";
    AppendQuoted(cmd, audio);
    cmd += L"-map 0:v:0 -map 1:a:0 -c copy -movflags +faststart ";
    AppendQuoted(cmd, out);

    STARTUPINFOW si{};
    si.cb = sizeof(si);
    si.dwFlags = STARTF_USESTDHANDLES;
    si.hStdInput = nul != INVALID_HANDLE_VALUE ? nul : GetStdHandle(STD_INPUT_HANDLE);
    si.hStdOutput = log;
    si.hStdError = log;
    PROCESS_INFORMATION pi{};
    std::vector<wchar_t> cmdBuf(cmd.begin(), cmd.end());
    cmdBuf.push_back(L'\0');

    BOOL started = CreateProcessW(nullptr, cmdBuf.data(), nullptr, nullptr, TRUE, CREATE_NO_WINDOW,
                                  nullptr, nullptr, &si, &pi);
    CloseHandle(log);
    if (nul != INVALID_HANDLE_VALUE) CloseHandle(nul);
    if (!started) {
        fs::remove(logPath, ec);
        err = L"failed to start ffmpeg";
        return false;
    }

    bool cancelled = false;
    for (;;) {
        DWORD w = WaitForSingleObject(pi.hProcess, 100);
        if (w == WAIT_OBJECT_0) break;
        if (cancel && cancel->load()) {
            TerminateProcess(pi.hProcess, 1);
            WaitForSingleObject(pi.hProcess, 3000);
            cancelled = true;
            break;
        }
    }
    DWORD code = 1;
    GetExitCodeProcess(pi.hProcess, &code);
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);

    if (cancelled) {
        fs::remove(out, ec);
        fs::remove(logPath, ec);
        err = L"cancelled";
        return false;
    }
    if (code != 0) {
        std::wstring tail = ReadLogTail(logPath);
        fs::remove(logPath, ec);
        fs::remove(out, ec);
        err = L"ffmpeg exited with code " + std::to_wstring(code);
        if (!tail.empty()) err += L": " + tail;
        return false;
    }
    fs::remove(logPath, ec);
    if (!FileExists(out)) {
        err = L"ffmpeg finished but the output file is missing";
        return false;
    }
    return true;
}

}  // namespace tg
