#include "update.h"

#include <windows.h>

#include <algorithm>
#include <atomic>
#include <cstdio>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <vector>

#include "downloader.h"
#include "sha256.h"
#include "util.h"
#include "version.h"

namespace fs = std::filesystem;

namespace tg {

namespace {

const char* kDefaultApi =
    "https://api.github.com/repos/Northern001/Lensing/releases?per_page=10";
const char* kReleasesPage = "https://github.com/Northern001/Lensing/releases";

std::string EnvUtf8(const wchar_t* name) {
    wchar_t buf[2048];
    DWORD n = GetEnvironmentVariableW(name, buf, 2048);
    if (n == 0 || n >= 2048) return "";
    return util::W2U8(std::wstring(buf, n));
}

// Reads a JSON string value starting at the first character after the opening
// quote. Stops at the closing quote; handles the common escapes.
bool ReadJsonString(const std::string& s, size_t start, size_t end, std::string& out,
                    size_t* after = nullptr) {
    std::string r;
    for (size_t i = start; i < end; ++i) {
        char c = s[i];
        if (c == '"') {
            out = std::move(r);
            if (after) *after = i + 1;
            return true;
        }
        if (c == '\\' && i + 1 < end) {
            char e = s[++i];
            switch (e) {
                case '"': r += '"'; break;
                case '\\': r += '\\'; break;
                case '/': r += '/'; break;
                case 'n': r += '\n'; break;
                case 'r': r += '\r'; break;
                case 't': r += '\t'; break;
                case 'u': {
                    if (i + 4 < end) {
                        unsigned v = 0;
                        for (int k = 0; k < 4; ++k) {
                            char h = s[++i];
                            v <<= 4;
                            if (h >= '0' && h <= '9') v |= h - '0';
                            else if (h >= 'a' && h <= 'f') v |= h - 'a' + 10;
                            else if (h >= 'A' && h <= 'F') v |= h - 'A' + 10;
                        }
                        if (v < 0x80) r += (char)v;
                        else r += '?';  // tags/URLs are ASCII; not worth a UTF-8 encoder
                    }
                    break;
                }
                default: r += e; break;
            }
        } else {
            r += c;
        }
    }
    return false;
}

bool FindField(const std::string& s, size_t start, size_t end, const char* key,
               std::string& out, size_t* valueEnd = nullptr) {
    std::string keyPat = std::string("\"") + key + "\"";
    size_t p = s.find(keyPat, start);
    while (p != std::string::npos && p < end) {
        size_t colon = s.find(':', p + keyPat.size());
        if (colon == std::string::npos || colon >= end) return false;
        size_t v = colon + 1;
        while (v < end && (s[v] == ' ' || s[v] == '\t' || s[v] == '\r' || s[v] == '\n')) ++v;
        if (v < end && s[v] == '"') {
            size_t after = 0;
            if (!ReadJsonString(s, v + 1, end, out, &after)) return false;
            if (valueEnd) *valueEnd = after;
            return true;
        }
        p = s.find(keyPat, p + keyPat.size());
    }
    return false;
}

bool FindAsset(const std::string& seg, const std::string& wantedName, std::string& browserUrl,
               std::string& apiUrl) {
    size_t pos = 0;
    while (true) {
        std::string name;
        size_t nameEnd = 0;
        if (!FindField(seg, pos, seg.size(), "name", name, &nameEnd)) return false;
        size_t nextName = seg.find("\"name\"", nameEnd);
        size_t objEnd = nextName == std::string::npos ? seg.size() : nextName;
        if (name == wantedName) {
            FindField(seg, nameEnd, objEnd, "browser_download_url", browserUrl);
            FindField(seg, nameEnd, objEnd, "url", apiUrl);
            return true;
        }
        if (nextName == std::string::npos) return false;
        pos = nextName;
    }
}

struct VersionParts {
    int v[4] = {0, 0, 0, 0};
    bool demo = false;
};

VersionParts ParseVersion(const std::string& raw) {
    VersionParts p;
    size_t i = 0;
    if (i < raw.size() && (raw[i] == 'v' || raw[i] == 'V')) ++i;
    int idx = 0;
    while (i < raw.size() && idx < 4) {
        if (raw[i] < '0' || raw[i] > '9') break;
        int n = 0;
        while (i < raw.size() && raw[i] >= '0' && raw[i] <= '9') {
            n = n * 10 + (raw[i] - '0');
            ++i;
        }
        p.v[idx++] = n;
        if (i < raw.size() && raw[i] == '.') {
            ++i;
            continue;
        }
        break;
    }
    p.demo = raw.find("-demo") != std::string::npos;
    return p;
}

bool RunHidden(const std::wstring& command, DWORD timeoutMs, DWORD& exitCode) {
    STARTUPINFOW si{};
    si.cb = sizeof(si);
    PROCESS_INFORMATION pi{};
    std::vector<wchar_t> buf(command.begin(), command.end());
    buf.push_back(L'\0');
    if (!CreateProcessW(nullptr, buf.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr,
                        nullptr, &si, &pi))
        return false;
    DWORD w = WaitForSingleObject(pi.hProcess, timeoutMs);
    if (w == WAIT_TIMEOUT) TerminateProcess(pi.hProcess, 1);
    GetExitCodeProcess(pi.hProcess, &exitCode);
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return w == WAIT_OBJECT_0;
}

std::wstring ExeDir() {
    wchar_t buf[MAX_PATH];
    DWORD n = GetModuleFileNameW(nullptr, buf, MAX_PATH);
    if (n == 0 || n >= MAX_PATH) return fs::current_path().wstring();
    return fs::path(std::wstring(buf, n)).parent_path().wstring();
}

std::wstring MakeTempDir(const std::string& version) {
    wchar_t tmp[MAX_PATH];
    DWORD n = GetTempPathW(MAX_PATH, tmp);
    std::wstring base = (n > 0 && n < MAX_PATH) ? std::wstring(tmp, n) : fs::temp_directory_path().wstring();
    std::wstring name = L"Lensing-update-" + util::U82W(version) + L"-" +
                        std::to_wstring(GetCurrentProcessId());
    fs::path p = fs::path(base) / name;
    std::error_code ec;
    fs::remove_all(p, ec);
    fs::create_directories(p, ec);
    return p.wstring();
}

bool ExtractZip(const std::wstring& zip, const std::wstring& dir, std::string& err) {
    std::error_code ec;
    fs::create_directories(dir, ec);
    wchar_t tar[MAX_PATH];
    DWORD found = SearchPathW(nullptr, L"tar.exe", nullptr, MAX_PATH, tar, nullptr);
    bool ok = false;
    if (found > 0 && found < MAX_PATH) {
        std::wstring cmd = L"\"" + std::wstring(tar) + L"\" -xf \"" + zip + L"\" -C \"" + dir + L"\"";
        DWORD code = 1;
        if (RunHidden(cmd, 60000, code) && code == 0) ok = true;
    }
    if (!ok) {
        auto psQuote = [](const std::wstring& s) {
            std::wstring out;
            for (wchar_t c : s) {
                if (c == L'\'') out += L"''";
                else out += c;
            }
            return out;
        };
        // PowerShell Expand-Archive fallback (no third-party dependency).
        std::wstring cmd = L"powershell.exe -NoProfile -ExecutionPolicy Bypass -Command \"Expand-Archive "
                           L"-LiteralPath '" + psQuote(zip) + L"' -DestinationPath '" + psQuote(dir) +
                           L"' -Force\"";
        DWORD code = 1;
        if (RunHidden(cmd, 120000, code) && code == 0) ok = true;
    }
    if (!ok) {
        err = "解压更新包失败（tar/PowerShell 均失败）";
        return false;
    }
    return true;
}

}  // namespace

std::string NormalizeVersion(const std::string& raw) {
    std::string s = raw;
    if (!s.empty() && (s[0] == 'v' || s[0] == 'V')) s.erase(0, 1);
    return s;
}

bool IsNewerVersion(const std::string& latest, const std::string& current) {
    VersionParts a = ParseVersion(latest);
    VersionParts b = ParseVersion(current);
    for (int i = 0; i < 4; ++i) {
        if (a.v[i] != b.v[i]) return a.v[i] > b.v[i];
    }
    if (a.demo != b.demo) return !a.demo;  // stable beats demo
    return false;
}

UpdateInfo CheckForUpdate(HttpClient& http, const std::string& currentVersion) {
    UpdateInfo info;
    std::string api = EnvUtf8(L"LENSING_UPDATE_API");
    if (api.empty()) api = EnvUtf8(L"TURBOGET_UPDATE_API");  // 1.0.x compatibility
    if (api.empty()) api = kDefaultApi;
    HeaderList headers = {
        {"Accept", "application/vnd.github+json"},
        {"User-Agent", "Lensing/" + std::string(kVersion)},
    };
    std::string body;
    body.reserve(256 * 1024);
    std::atomic<bool> cancel{false};
    std::string err;
    auto sink = [&](const char* data, size_t n) {
        if (body.size() + n > 4 * 1024 * 1024) return false;
        body.append(data, n);
        return true;
    };
    if (!http.FetchStream(util::U82W(api), sink, cancel, err, headers)) {
        info.error = "检查更新失败: " + err;
        return info;
    }
    info.ok = true;

    // Walk the releases array. Each release object starts at a tag_name field;
    // the first object with a win64 zip wins.
    size_t pos = 0;
    while (true) {
        std::string tag;
        size_t tagEnd = 0;
        if (!FindField(body, pos, body.size(), "tag_name", tag, &tagEnd)) break;
        size_t next = body.find("\"tag_name\":\"", tagEnd);
        size_t segEnd = next == std::string::npos ? body.size() : next;
        std::string seg = body.substr(tagEnd, segEnd - tagEnd);
        pos = segEnd;

        std::string zipName = "Lensing-" + NormalizeVersion(tag) + "-win64.zip";
        std::string zipUrl, zipApi;
        if (!FindAsset(seg, zipName, zipUrl, zipApi)) continue;

        std::string releaseUrl, sumsUrl, sumsApi;
        FindField(seg, 0, seg.size(), "html_url", releaseUrl);
        FindAsset(seg, "SHA256SUMS.txt", sumsUrl, sumsApi);
        info.tag = tag;
        info.latestVersion = NormalizeVersion(tag);
        info.releaseUrl = releaseUrl.empty() ? kReleasesPage : releaseUrl;
        info.zipUrl = zipUrl;
        info.zipApiUrl = zipApi;
        info.sumsUrl = sumsUrl;
        info.sumsApiUrl = sumsApi;
        info.available = IsNewerVersion(tag, currentVersion);
        return info;
    }
    info.ok = false;
    info.error = "没有找到带 win64 安装包的发布版本";
    return info;
}

bool DownloadUpdatePackage(HttpClient& http, const UpdateInfo& info,
                           const std::wstring& destZip, std::string& err,
                           const std::function<void(int)>& progress) {
    if (!info.available) {
        err = "当前已是最新版本";
        return false;
    }
    HeaderList headers = {
        {"Accept", "application/octet-stream"},
        {"User-Agent", "Lensing/" + std::string(kVersion)},
    };
    // Checksum first: never run an update we cannot verify.
    std::string sums;
    std::atomic<bool> cancel{false};
    auto sink = [&](const char* data, size_t n) {
        if (sums.size() + n > 256 * 1024) return false;
        sums.append(data, n);
        return true;
    };
    HeaderList textHeaders = {{"Accept", "text/plain"}, {"User-Agent", "Lensing/" + std::string(kVersion)}};
    bool gotSums = false;
    if (!info.sumsUrl.empty())
        gotSums = http.FetchStream(util::U82W(info.sumsUrl), sink, cancel, err, textHeaders);
    if (!gotSums && !info.sumsApiUrl.empty()) {
        sums.clear();
        gotSums = http.FetchStream(util::U82W(info.sumsApiUrl), sink, cancel, err, headers);
    }
    if (!gotSums) {
        err = "无法获取 SHA256SUMS.txt，已取消自动更新（请手动下载）";
        return false;
    }
    std::string wanted = "Lensing-" + info.latestVersion + "-win64.zip";
    std::string expected;
    size_t p = 0;
    while (p < sums.size()) {
        size_t eol = sums.find('\n', p);
        std::string line = sums.substr(p, eol == std::string::npos ? std::string::npos : eol - p);
        p = eol == std::string::npos ? sums.size() : eol + 1;
        while (!line.empty() && (line.back() == '\r' || line.back() == ' ')) line.pop_back();
        if (line.size() < 64) continue;
        std::string hash = line.substr(0, 64);
        if (line.find(wanted) != std::string::npos) {
            expected = hash;
            break;
        }
    }
    if (expected.size() != 64) {
        err = "SHA256SUMS.txt 中没有该版本的校验和";
        return false;
    }

    std::error_code ec;
    fs::remove(destZip, ec);
    auto runDownload = [&](const std::string& url, bool api) -> bool {
        DownloadOptions o;
        o.url = util::U82W(url);
        o.urlUtf8 = url;
        o.outputPath = destZip;
        o.threads = 4;
        o.chunkSize = 2ull * 1024 * 1024;
        o.retries = 3;
        o.force = true;
        o.autoRename = false;
        o.quiet = true;
        if (api) o.extraHeaders = headers;
        int last = -1;
        o.onProgress = [&](uint64_t done, uint64_t total) {
            if (progress && total) {
                int pct = (int)(done * 100 / total);
                if (pct != last) {
                    last = pct;
                    progress(pct);
                }
            }
        };
        Downloader dl(http, o);
        DownloadResult r = dl.Run();
        if (!r.ok) {
            err = r.error;
            return false;
        }
        return true;
    };
    bool ok = false;
    if (!info.zipUrl.empty()) ok = runDownload(info.zipUrl, false);
    if (!ok && !info.zipApiUrl.empty()) {
        fs::remove(destZip, ec);
        ok = runDownload(info.zipApiUrl, true);
    }
    if (!ok) {
        err = "下载更新包失败: " + err;
        return false;
    }

    std::string hashErr;
    std::string got = Sha256OfFile(destZip, hashErr);
    std::transform(got.begin(), got.end(), got.begin(),
                   [](unsigned char c) { return (char)tolower(c); });
    std::transform(expected.begin(), expected.end(), expected.begin(),
                   [](unsigned char c) { return (char)tolower(c); });
    if (got != expected) {
        err = "更新包 SHA256 校验失败，已删除下载文件";
        fs::remove(destZip, ec);
        return false;
    }
    if (progress) progress(100);
    return true;
}

bool ApplyUpdate(const std::wstring& zipPath, const UpdateInfo& info, bool restartGui,
                 std::string& err) {
    std::error_code ec;
    if (!fs::is_regular_file(zipPath, ec)) {
        err = "更新包不存在";
        return false;
    }
    const std::wstring installDir = ExeDir();
    // Fail early if the installation directory is not writable.
    std::wstring probe = installDir + L"\\Lensing.write-test";
    HANDLE h = CreateFileW(probe.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS,
                           FILE_ATTRIBUTE_TEMPORARY, nullptr);
    if (h == INVALID_HANDLE_VALUE) {
        err = "安装目录不可写，无法自动更新；请把 Lensing 放到可写目录或手动解压更新包";
        return false;
    }
    CloseHandle(h);
    fs::remove(probe, ec);

    const std::wstring extractDir = MakeTempDir(info.latestVersion);
    if (!ExtractZip(zipPath, extractDir, err)) return false;
    fs::path src = fs::path(extractDir) / L"Lensing";
    if (!fs::is_regular_file(src / L"lensing-gui.exe", ec) ||
        !fs::is_regular_file(src / L"browser-extension" / L"manifest.json", ec)) {
        err = "更新包结构不正确（缺少 Lensing/ 运行文件）";
        fs::remove_all(extractDir, ec);
        return false;
    }

    auto psQuote = [](std::wstring s) {
        std::wstring out;
        for (wchar_t c : s) {
            if (c == L'\'') out += L"''";
            else out += c;
        }
        return out;
    };
    wchar_t tmp[MAX_PATH];
    DWORD n = GetTempPathW(MAX_PATH, tmp);
    std::wstring tempRoot = (n > 0 && n < MAX_PATH) ? std::wstring(tmp, n)
                                                    : fs::temp_directory_path().wstring();
    std::wstring script = tempRoot + L"Lensing-update-" + std::to_wstring(GetCurrentProcessId()) +
                          L".ps1";
    std::wstring log = tempRoot + L"Lensing-update-error.log";
    std::string ps;
    ps += "\xEF\xBB\xBF";  // UTF-8 BOM for PowerShell 5.1 + Unicode paths
    ps += "$ErrorActionPreference='Stop'\r\n";
    ps += "Start-Sleep -Seconds 2\r\n";
    ps += "$src='" + util::W2U8(psQuote((src).wstring())) + "'\r\n";
    ps += "$dst='" + util::W2U8(psQuote(installDir)) + "'\r\n";
    ps += "$ok=$false\r\n";
    ps += "$lastError=''\r\n";
    ps += "for($i=0;$i -lt 40;$i++){\r\n";
    ps += "  try { Copy-Item -Path (Join-Path $src '*') -Destination $dst -Recurse -Force; $ok=$true; break }\r\n";
    ps += "  catch { $lastError=$_.Exception.Message; Start-Sleep -Milliseconds 500 }\r\n";
    ps += "}\r\n";
    ps += "if($ok){ Set-Content -LiteralPath (Join-Path $dst 'Lensing.extension-updated') -Value '1' -Encoding ASCII }\r\n";
    ps += "else { $lastError | Out-File -LiteralPath '" + util::W2U8(psQuote(log)) + "' -Encoding UTF8 }\r\n";
    if (restartGui) {
        ps += "if($ok){ Start-Process -FilePath (Join-Path $dst 'lensing-gui.exe') }\r\n";
    }
    ps += "Remove-Item -LiteralPath '" + util::W2U8(psQuote(extractDir)) +
          "' -Recurse -Force -ErrorAction SilentlyContinue\r\n";
    ps += "Remove-Item -LiteralPath '" + util::W2U8(psQuote(zipPath)) +
          "' -Force -ErrorAction SilentlyContinue\r\n";
    ps += "Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue\r\n";
    {
        FILE* f = _wfopen(script.c_str(), L"wb");
        if (!f) {
            err = "无法写入更新脚本";
            fs::remove_all(extractDir, ec);
            return false;
        }
        fwrite(ps.data(), 1, ps.size(), f);
        fclose(f);
    }
    std::wstring cmd = L"powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" +
                       script + L"\"";
    STARTUPINFOW si{};
    si.cb = sizeof(si);
    PROCESS_INFORMATION pi{};
    std::vector<wchar_t> buf(cmd.begin(), cmd.end());
    buf.push_back(L'\0');
    if (!CreateProcessW(nullptr, buf.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr,
                        nullptr, &si, &pi)) {
        err = "无法启动更新程序";
        fs::remove_all(extractDir, ec);
        return false;
    }
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return true;
}

}  // namespace tg
