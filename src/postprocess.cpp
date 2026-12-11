#include "postprocess.h"

#include <windows.h>

#include <algorithm>
#include <cctype>
#include <cwctype>
#include <filesystem>
#include <string>
#include <vector>

#include "mux.h"
#include "util.h"

namespace fs = std::filesystem;

namespace tg {
namespace {

std::string Trim(const std::string& s) {
    size_t a = s.find_first_not_of(" \t\r\n");
    size_t b = s.find_last_not_of(" \t\r\n");
    if (a == std::string::npos) return "";
    return s.substr(a, b - a + 1);
}

std::string Lower(std::string s) {
    for (char& c : s) c = (char)std::tolower((unsigned char)c);
    return s;
}

std::wstring Quote(const std::wstring& s) {
    return L"\"" + s + L"\"";
}

bool RunProcess(const std::wstring& cmdline, DWORD& exitCode, std::string& err) {
    std::vector<wchar_t> buf(cmdline.begin(), cmdline.end());
    buf.push_back(L'\0');
    STARTUPINFOW si{};
    si.cb = sizeof(si);
    si.dwFlags = STARTF_USESHOWWINDOW;
    si.wShowWindow = SW_HIDE;
    PROCESS_INFORMATION pi{};
    if (!CreateProcessW(nullptr, buf.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr,
                        nullptr, &si, &pi)) {
        err = "cannot start process (" + std::to_string(GetLastError()) + ")";
        return false;
    }
    WaitForSingleObject(pi.hProcess, INFINITE);
    DWORD code = 1;
    GetExitCodeProcess(pi.hProcess, &code);
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    exitCode = code;
    return true;
}

bool FileNonEmpty(const fs::path& p) {
    std::error_code ec;
    return fs::exists(p, ec) && !ec && fs::is_regular_file(p, ec) &&
           fs::file_size(p, ec) > 0 && !ec;
}

std::wstring FfmpegOrEmpty() {
    static std::wstring cached;
    static bool probed = false;
    if (!probed) {
        probed = true;
        cached = FindFfmpeg();
    }
    return cached;
}

bool FfmpegRun(const std::wstring& input, const std::wstring& output,
               const std::wstring& args, std::string& err) {
    const std::wstring ffmpeg = FfmpegOrEmpty();
    if (ffmpeg.empty()) {
        err = "ffmpeg not found";
        return false;
    }
    const std::wstring cmd = Quote(ffmpeg) + L" -hide_banner -loglevel error -y -i " +
                             Quote(input) + L" " + args + L" " + Quote(output);
    DWORD code = 1;
    if (!RunProcess(cmd, code, err)) return false;
    if (code != 0) {
        err = "ffmpeg exit " + std::to_string(code);
        return false;
    }
    if (!FileNonEmpty(fs::path(output))) {
        err = "ffmpeg produced no output";
        return false;
    }
    return true;
}

std::wstring FindMpCmdRun() {
    wchar_t programData[MAX_PATH] = {0};
    DWORD n = GetEnvironmentVariableW(L"ProgramData", programData, MAX_PATH);
    if (n > 0 && n < MAX_PATH) {
        fs::path platform = fs::path(programData) / L"Microsoft" / L"Windows Defender" /
                            L"Platform";
        std::error_code ec;
        std::vector<fs::path> dirs;
        for (fs::directory_iterator it(platform, ec), end; !ec && it != end; it.increment(ec))
            if (it->is_directory(ec)) dirs.push_back(it->path());
        std::sort(dirs.begin(), dirs.end(),
                  [](const fs::path& a, const fs::path& b) { return a > b; });
        for (const auto& dir : dirs) {
            fs::path exe = dir / L"MpCmdRun.exe";
            if (fs::exists(exe, ec)) return exe.wstring();
        }
    }
    wchar_t programFiles[MAX_PATH] = {0};
    n = GetEnvironmentVariableW(L"ProgramFiles", programFiles, MAX_PATH);
    if (n > 0 && n < MAX_PATH) {
        fs::path legacy = fs::path(programFiles) / L"Windows Defender" / L"MpCmdRun.exe";
        std::error_code ec;
        if (fs::exists(legacy, ec)) return legacy.wstring();
    }
    return L"";
}

std::wstring FindTar() {
    wchar_t sys[MAX_PATH] = {0};
    UINT n = GetSystemDirectoryW(sys, MAX_PATH);
    if (n > 0 && n < MAX_PATH) {
        fs::path p = fs::path(sys) / L"tar.exe";
        std::error_code ec;
        if (fs::exists(p, ec)) return p.wstring();
    }
    return L"";
}

bool MakeZip(const fs::path& input, const fs::path& zip, bool force, std::string& err) {
    std::error_code ec;
    if (fs::exists(zip, ec) && !force) {
        err = "zip exists (use --force to overwrite)";
        return false;
    }
    fs::remove(zip, ec);
    const std::wstring tar = FindTar();
    if (!tar.empty()) {
        const std::wstring cmd = Quote(tar) + L" -a -c -f " + Quote(zip.wstring()) + L" -C " +
                                 Quote(input.parent_path().wstring()) + L" " +
                                 Quote(input.filename().wstring());
        DWORD code = 1;
        if (!RunProcess(cmd, code, err)) return false;
        if (code == 0 && FileNonEmpty(zip)) return true;
        err = "tar exit " + std::to_string(code);
    }
    // Fallback: PowerShell Compress-Archive.
    auto psQuote = [](const std::wstring& s) {
        std::wstring out = L"'";
        for (wchar_t c : s) {
            if (c == L'\'') out += L"''";
            else out += c;
        }
        out += L"'";
        return out;
    };
    const std::wstring cmd =
        L"powershell.exe -NoProfile -NonInteractive -Command \"Compress-Archive -LiteralPath " +
        psQuote(input.wstring()) + L" -DestinationPath " + psQuote(zip.wstring()) +
        L" -Force\"";
    DWORD code = 1;
    if (!RunProcess(cmd, code, err)) return false;
    if (code != 0 || !FileNonEmpty(zip)) {
        err = "Compress-Archive failed (exit " + std::to_string(code) + ")";
        return false;
    }
    return true;
}

std::string SizeText(const fs::path& p) {
    std::error_code ec;
    uint64_t n = fs::file_size(p, ec);
    if (ec) return "";
    return util::FormatBytes(n);
}

}  // namespace

bool ParsePostAction(const std::string& spec, PostAction& out, std::string& err) {
    std::string s = Lower(Trim(spec));
    std::string name = s, arg;
    size_t colon = s.find(':');
    if (colon != std::string::npos) {
        name = s.substr(0, colon);
        arg = Trim(s.substr(colon + 1));
    }
    if (name == "extract-audio") {
        if (!arg.empty()) {
            err = "extract-audio takes no argument";
            return false;
        }
        out.kind = PostKind::ExtractAudio;
        out.arg.clear();
        return true;
    }
    if (name == "archive") {
        if (!arg.empty()) {
            err = "archive takes no argument";
            return false;
        }
        out.kind = PostKind::Archive;
        out.arg.clear();
        return true;
    }
    if (name == "scan") {
        if (!arg.empty()) {
            err = "scan takes no argument";
            return false;
        }
        out.kind = PostKind::Scan;
        out.arg.clear();
        return true;
    }
    if (name == "remux" || name == "transcode") {
        if (arg != "mp4" && arg != "mkv") {
            err = name + " expects mp4 or mkv (e.g. " + name + ":mkv)";
            return false;
        }
        out.kind = name == "remux" ? PostKind::Remux : PostKind::Transcode;
        out.arg = arg;
        return true;
    }
    err = "unknown post action: " + spec;
    return false;
}

PostOutcome RunPostActions(const std::vector<PostAction>& actions,
                           const std::wstring& inputPath, bool force) {
    PostOutcome out;
    if (actions.empty() || inputPath.empty()) return out;
    const fs::path input(inputPath);
    std::error_code ec;
    if (!fs::exists(input, ec)) {
        out.warnings.push_back("post: input file is missing");
        return out;
    }
    const fs::path dir = input.parent_path();
    const std::wstring stem = input.stem().wstring();
    const std::wstring ext = input.extension().wstring();
    for (const auto& action : actions) {
        switch (action.kind) {
            case PostKind::ExtractAudio: {
                fs::path target = dir / (stem + L".m4a");
                if (target == input) {
                    out.warnings.push_back("post extract-audio: input is already an audio file");
                    break;
                }
                if (fs::exists(target, ec) && !force) {
                    out.warnings.push_back("post extract-audio skipped (exists): " +
                                           util::W2U8(target.wstring()));
                    break;
                }
                std::string err;
                bool ok = FfmpegRun(input.wstring(), target.wstring(), L"-vn -c:a copy", err);
                if (!ok)
                    ok = FfmpegRun(input.wstring(), target.wstring(),
                                   L"-vn -c:a aac -b:a 192k", err);
                if (ok)
                    out.notes.push_back("post: audio -> " + util::W2U8(target.wstring()));
                else
                    out.warnings.push_back("post extract-audio failed: " + err);
                break;
            }
            case PostKind::Remux:
            case PostKind::Transcode: {
                const bool remux = action.kind == PostKind::Remux;
                fs::path target =
                    dir / (stem + (remux ? L"." : L".transcoded.") + util::U82W(action.arg));
                if (fs::exists(target, ec) && !force) {
                    out.warnings.push_back("post " + std::string(remux ? "remux" : "transcode") +
                                           " skipped (exists): " + util::W2U8(target.wstring()));
                    break;
                }
                std::wstring args;
                if (remux) {
                    args = L"-map 0 -c copy";
                    if (action.arg == "mp4") args += L" -movflags +faststart";
                } else {
                    args = L"-c:v libx264 -preset medium -crf 23 -c:a aac -b:a 192k";
                }
                std::string err;
                if (FfmpegRun(input.wstring(), target.wstring(), args, err)) {
                    out.notes.push_back("post: " + std::string(remux ? "remuxed" : "transcoded") +
                                        " -> " + util::W2U8(target.wstring()) + " (" +
                                        SizeText(target) + ")");
                } else {
                    out.warnings.push_back("post " + std::string(remux ? "remux" : "transcode") +
                                           " failed: " + err);
                }
                break;
            }
            case PostKind::Archive: {
                fs::path zip = fs::path(input.wstring() + L".zip");
                std::string err;
                if (MakeZip(input, zip, force, err)) {
                    out.notes.push_back("post: archived -> " + util::W2U8(zip.wstring()) + " (" +
                                        SizeText(zip) + ")");
                } else {
                    out.warnings.push_back("post archive failed: " + err);
                }
                break;
            }
            case PostKind::Scan: {
                const std::wstring mp = FindMpCmdRun();
                if (mp.empty()) {
                    out.warnings.push_back(
                        "post scan skipped: Windows Defender command line not found");
                    break;
                }
                const std::wstring cmd = Quote(mp) +
                                         L" -Scan -ScanType 3 -DisableRemediation -File " +
                                         Quote(input.wstring());
                std::string err;
                DWORD code = 1;
                if (!RunProcess(cmd, code, err)) {
                    out.warnings.push_back("post scan failed: " + err);
                } else if (code == 0) {
                    out.notes.push_back("post: scan clean");
                } else if (code == 2) {
                    out.warnings.push_back("post scan: threats found (exit 2)");
                } else {
                    out.warnings.push_back("post scan finished with exit " +
                                           std::to_string(code));
                }
                break;
            }
        }
    }
    return out;
}

std::string FormatPostAction(const PostAction& action) {
    switch (action.kind) {
        case PostKind::ExtractAudio: return "extract-audio";
        case PostKind::Remux: return "remux:" + (action.arg.empty() ? "mp4" : action.arg);
        case PostKind::Transcode:
            return "transcode:" + (action.arg.empty() ? "mp4" : action.arg);
        case PostKind::Archive: return "archive";
        case PostKind::Scan: return "scan";
    }
    return "";
}

std::string JoinPostActions(const std::vector<PostAction>& actions) {
    std::string s;
    for (const auto& a : actions) {
        if (!s.empty()) s += ",";
        s += FormatPostAction(a);
    }
    return s;
}

std::string JoinPostOutcome(const PostOutcome& outcome) {
    std::string s;
    auto add = [&](const std::string& part) {
        if (!s.empty()) s += "; ";
        s += part;
    };
    for (const auto& n : outcome.notes) add(n);
    for (const auto& w : outcome.warnings) add(w);
    return s;
}

}  // namespace tg
