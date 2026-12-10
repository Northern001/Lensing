#include <windows.h>
#include <shellapi.h>

#include <cstdio>
#include <filesystem>
#include <iostream>
#include <string>

#include "api_server.h"
#include "downloader.h"
#include "http_client.h"
#include "update.h"
#include "util.h"
#include "version.h"

namespace {

void PrintUsage() {
    std::string u =
        "TurboGet " + std::string(tg::kVersion) +
        " - multi-connection segmented downloader\n"
        "\n"
        "Usage:\n"
        "  turboget <url> [options]\n"
        "  turboget serve [--port <n>] [--dir <path>] [download defaults]\n"
        "\n"
        "Options:\n"
        "  -o, --output <file>      Output path (default: file name from URL)\n"
        "  -t, --threads <n>        Parallel connections, 1-32 (default 8)\n"
        "  -c, --chunk-size <KiB>   Chunk size in KiB, 16-65536 (default 1024)\n"
        "      --retries <n>        Retries per chunk, 0-20 (default 5)\n"
        "      --limit <KiB/s>      Global speed cap for this task, 0 = off\n"
        "      --proxy <host:port>  HTTP proxy (default: system proxy settings)\n"
        "      --cookie \"a=b; c=d\"  Cookie header for the request\n"
        "      --expect-sha256 <h>  Verify the SHA-256 of the result\n"
        "      --header \"K: V\"      Extra request header (repeatable, e.g. Referer)\n"
        "  -f, --force              Overwrite existing file / restart fresh\n"
        "  -q, --quiet              Hide live progress\n"
        "  -h, --help               Show this help\n"
        "      --check-update       Check GitHub for a newer release (exit 10 if found)\n"
        "      --update             Download and apply the latest release\n"
        "\n"
        "Serve mode (browser integration):\n"
        "      --port <n>           Local API port (default 8765, loopback only)\n"
        "      --dir <path>         Download directory (default: %USERPROFILE%\\Downloads)\n"
        "      --token <text>       Require token=<text> on every API call\n"
        "      --limit <KiB/s>      Default speed cap for API tasks, 0 = off\n"
        "  API: /api/ping, /api/download, /api/tasks, /api/tasks/<id>, .../cancel\n"
        "\n"
        "Exit codes:\n"
        "  0 ok   1 local error   2 output/state conflict   3 sha256 mismatch\n"
        "  5 network/server error   10 update available   130 interrupted\n";
    std::cout << u;
}

int ClampInt(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }

bool HasHttpScheme(const std::wstring& url) {
    return url.rfind(L"http://", 0) == 0 || url.rfind(L"https://", 0) == 0;
}

bool ParseHeaderArg(const std::wstring& raw, tg::HeaderList& out, std::string& err) {
    std::string s = util::W2U8(raw);
    size_t colon = s.find(':');
    if (colon == std::string::npos || colon == 0) {
        err = "header must look like \"Name: value\"";
        return false;
    }
    std::string name = s.substr(0, colon);
    std::string value = s.substr(colon + 1);
    auto trim = [](std::string& t) {
        size_t a = t.find_first_not_of(" \t");
        size_t b = t.find_last_not_of(" \t");
        if (a == std::string::npos)
            t.clear();
        else
            t = t.substr(a, b - a + 1);
    };
    trim(name);
    trim(value);
    if (name.empty() || name.find_first_of("\r\n") != std::string::npos ||
        value.find_first_of("\r\n") != std::string::npos) {
        err = "invalid header name/value";
        return false;
    }
    out.emplace_back(name, value);
    return true;
}

int RunMain(int argc, wchar_t** argv) {
    std::wstring url;
    std::wstring output;
    int threads = 8;
    int chunkKiB = 0;
    int retries = 5;
    int limitKiB = 0;
    std::string expectSha;
    bool force = false;
    bool quiet = false;
    std::wstring proxy;
    std::string cookieVal;
    tg::HeaderList extraHeaders;
    bool serveMode = false;
    bool checkUpdate = false;
    bool applyUpdate = false;
    int servePort = 8765;
    std::wstring serveDir;
    std::string apiToken;

    for (int i = 1; i < argc; ++i) {
        std::wstring arg = argv[i];
        std::wstring key = arg;
        std::wstring inlineVal;
        bool hasInline = false;
        size_t eq = arg.find(L'=');
        if (arg.rfind(L"--", 0) == 0 && eq != std::wstring::npos) {
            key = arg.substr(0, eq);
            inlineVal = arg.substr(eq + 1);
            hasInline = true;
        }
        auto takeValue = [&](std::wstring& out) -> bool {
            if (hasInline) {
                out = inlineVal;
                return true;
            }
            if (i + 1 < argc) {
                out = argv[++i];
                return true;
            }
            return false;
        };

        if (key == L"--check-update") {
            checkUpdate = true;
        } else if (key == L"--update") {
            applyUpdate = true;
        } else if (key == L"-h" || key == L"--help") {
            PrintUsage();
            return 0;
        } else if (key == L"-o" || key == L"--output") {
            if (!takeValue(output)) {
                std::cerr << "[TurboGet] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
        } else if (key == L"-t" || key == L"--threads") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[TurboGet] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            threads = ClampInt(_wtoi(v.c_str()), 1, 32);
        } else if (key == L"-c" || key == L"--chunk-size") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[TurboGet] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            chunkKiB = ClampInt(_wtoi(v.c_str()), 0, 65536);
        } else if (key == L"--retries") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[TurboGet] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            retries = ClampInt(_wtoi(v.c_str()), 0, 20);
        } else if (key == L"--limit") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[TurboGet] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            limitKiB = ClampInt(_wtoi(v.c_str()), 0, 1024 * 1024);
        } else if (key == L"--proxy") {
            if (!takeValue(proxy)) {
                std::cerr << "[TurboGet] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
        } else if (key == L"--cookie") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[TurboGet] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            cookieVal = util::W2U8(v);
            if (cookieVal.find_first_of("\r\n") != std::string::npos) {
                std::cerr << "[TurboGet] ERROR: invalid cookie value\n";
                return 1;
            }
        } else if (key == L"--token") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[TurboGet] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            apiToken = util::W2U8(v);
            if (apiToken.find_first_of("\r\n") != std::string::npos) {
                std::cerr << "[TurboGet] ERROR: invalid token\n";
                return 1;
            }
        } else if (key == L"--expect-sha256") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[TurboGet] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            expectSha = util::ToLower(util::W2U8(v));
        } else if (key == L"--header") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[TurboGet] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            std::string herr;
            if (!ParseHeaderArg(v, extraHeaders, herr)) {
                std::cerr << "[TurboGet] ERROR: " << herr << "\n";
                return 1;
            }
        } else if (key == L"--port") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[TurboGet] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            servePort = ClampInt(_wtoi(v.c_str()), 1, 65535);
        } else if (key == L"--dir") {
            if (!takeValue(serveDir)) {
                std::cerr << "[TurboGet] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
        } else if (key == L"-f" || key == L"--force") {
            force = true;
        } else if (key == L"-q" || key == L"--quiet") {
            quiet = true;
        } else if (!key.empty() && key[0] == L'-') {
            std::cerr << "[TurboGet] ERROR: unknown option " << util::W2U8(key) << "\n\n";
            PrintUsage();
            return 1;
        } else if (key == L"serve" && !serveMode && url.empty()) {
            serveMode = true;
        } else if (url.empty() && !serveMode) {
            url = key;
        } else {
            std::cerr << "[TurboGet] ERROR: unexpected argument " << util::W2U8(key) << "\n";
            return 1;
        }
    }

    if (checkUpdate || applyUpdate) {
        tg::HttpClient http;
        std::string initErr;
        if (!http.Init(initErr, proxy)) {
            std::cerr << "更新检查失败: " << initErr << "\n";
            return 5;
        }
        tg::UpdateInfo info = tg::CheckForUpdate(http, tg::kVersion);
        if (!info.ok) {
            std::cerr << info.error << "\n";
            return 5;
        }
        std::cout << "当前版本: " << tg::kVersion << "\n";
        std::cout << "最新版本: " << info.latestVersion << " (" << info.tag << ")\n";
        if (!info.available) {
            std::cout << "已是最新版本。\n";
            return 0;
        }
        std::cout << "发现新版本: " << info.releaseUrl << "\n";
        if (!applyUpdate) return 10;

        wchar_t tmp[MAX_PATH];
        DWORD n = GetTempPathW(MAX_PATH, tmp);
        std::wstring dir = (n > 0 && n < MAX_PATH) ? std::wstring(tmp, n) : L".\\";
        std::wstring zip = dir + L"TurboGet-update-" + util::U82W(info.latestVersion) + L".zip";
        int lastPct = -10;
        bool ok = tg::DownloadUpdatePackage(http, info, zip, initErr, [&](int pct) {
            if (pct >= lastPct + 10 || pct == 100) {
                lastPct = pct;
                std::cout << "下载更新 " << pct << "%" << std::endl;
            }
        });
        if (!ok) {
            std::cerr << initErr << "\n";
            return 5;
        }
        if (!tg::ApplyUpdate(zip, info, false, initErr)) {
            std::cerr << initErr << "\n";
            return 5;
        }
        std::cout << "更新包已准备，程序退出后自动替换；请重新运行 turboget。\n";
        return 0;
    }

    if (serveMode) {
        tg::HttpClient http;
        std::string err;
        if (!http.Init(err, proxy)) {
            std::cerr << "[TurboGet] ERROR: " << err << "\n";
            return 1;
        }
        tg::ServeOptions so;
        so.port = servePort;
        so.downloadDir = serveDir;
        so.threads = threads;
        so.chunkSize = (uint64_t)chunkKiB * 1024;
        so.retries = retries;
        so.token = apiToken;
        so.limitBytesPerSec = (uint64_t)limitKiB * 1024;
        return tg::RunApiServer(http, so);
    }

    if (url.empty()) {
        PrintUsage();
        return 1;
    }
    if (!HasHttpScheme(url)) {
        std::cerr << "[TurboGet] ERROR: URL must start with http:// or https://\n";
        return 1;
    }

    std::wstring outDir = std::filesystem::path(output).parent_path().wstring();
    if (!output.empty() && !outDir.empty()) {
        std::error_code ec;
        if (!std::filesystem::exists(outDir, ec)) {
            std::cerr << "[TurboGet] ERROR: output directory does not exist: " << util::W2U8(outDir)
                      << "\n";
            return 1;
        }
    }

    tg::PrintLine("[TurboGet] " + std::string(tg::kVersion) + " - segmented downloader");
    tg::PrintLine("[TurboGet] URL: " + util::W2U8(url));

    tg::HttpClient http;
    std::string err;
    if (!http.Init(err, proxy)) {
        std::cerr << "[TurboGet] ERROR: " << err << "\n";
        return 1;
    }

    if (!cookieVal.empty()) extraHeaders.emplace_back("Cookie", cookieVal);

    tg::DownloadOptions opt;
    opt.url = url;
    opt.urlUtf8 = util::W2U8(url);
    opt.outputPath = output;
    opt.outputDir = std::filesystem::current_path().wstring();
    opt.threads = threads;
    opt.chunkSize = (uint64_t)chunkKiB * 1024;
    opt.retries = retries;
    opt.limitBytesPerSec = (uint64_t)limitKiB * 1024;
    opt.force = force;
    opt.quiet = quiet;
    opt.extraHeaders = extraHeaders;

    tg::Downloader dl(http, opt);
    tg::DownloadResult result = dl.Run();

    if (!result.ok) {
        std::cerr << "[TurboGet] ERROR: " << result.error << "\n";
        return result.exitCode;
    }

    tg::PrintLine("[TurboGet] Saved: " + util::W2U8(result.outputPath));
    {
        char buf[256];
        snprintf(buf, sizeof(buf), "[TurboGet] Size: %llu bytes (%s)",
                 (unsigned long long)result.size, util::FormatBytes(result.size).c_str());
        tg::PrintLine(buf);
        double avg = result.seconds > 0.001 ? (double)result.size / result.seconds : 0.0;
        snprintf(buf, sizeof(buf), "[TurboGet] Time: %s, average %s",
                 util::FormatDuration(result.seconds).c_str(), util::FormatSpeed(avg).c_str());
        tg::PrintLine(buf);
    }
    if (!result.sha256Hex.empty()) tg::PrintLine("SHA-256: " + result.sha256Hex);

    if (!expectSha.empty()) {
        std::string got = util::ToLower(result.sha256Hex);
        if (got != expectSha) {
            std::cerr << "[TurboGet] ERROR: SHA-256 mismatch (expected " << expectSha << ")\n";
            return 3;
        }
        tg::PrintLine("[TurboGet] SHA-256 verified OK");
    }
    return 0;
}

}  // namespace

int main() {
    SetConsoleOutputCP(CP_UTF8);
    SetConsoleCP(CP_UTF8);
    std::ios::sync_with_stdio(false);

    int argc = 0;
    LPWSTR* argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    if (!argv) return 1;
    int rc = RunMain(argc, argv);
    LocalFree(argv);
    return rc;
}
