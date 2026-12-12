#include <windows.h>
#include <shellapi.h>

#include <algorithm>
#include <cstdio>
#include <filesystem>
#include <vector>
#include <iostream>
#include <string>

#include "api_server.h"
#include "downloader.h"
#include "grab.h"
#include "http_client.h"
#include "postprocess.h"
#include "resolver.h"
#include "update.h"
#include "util.h"
#include "version.h"

namespace {

void PrintUsage() {
    std::string u =
        "Lensing " + std::string(tg::kVersion) +
        " - multi-connection segmented downloader\n"
        "Platform: Windows 10/11 x64 (win64)\n"
        "\n"
        "Usage:\n"
        "  lensing <url> [options]\n"
        "  lensing grab <url> [--depth <n>] [--accept <ext,ext|*>] [--dir <path>]\n"
        "  lensing resolve <url> [--cookie <c>] [--password <p>] [--resolver <cmd>]\n"
        "  lensing serve [--port <n>] [--dir <path>] [download defaults]\n"
        "  lensing \"https://host/img_[001-200].png\"   # wildcard batch\n"
        "\n"
        "  Site grabber: `lensing grab --help` for depth/rules/size filters.\n"
        "  FTP/FTPS: `lensing ftp://user:pass@host/path` or ftps:// (implicit TLS);\n"
        "  downloaded through the system curl (Schannel), with --user and resume.\n"
        "\n"
        "Options:\n"
        "  -o, --output <file>      Output path (default: file name from URL)\n"
        "  -t, --threads <n>        Parallel connections, 1-32 (default 8)\n"
        "      --threads-min <n>    Adaptive connections: start at n (1-32, with --threads-max)\n"
        "      --threads-max <n>    Grow up to n when throughput rises, shrink on errors/drops\n"
        "  -c, --chunk-size <KiB>   Chunk size in KiB, 16-65536 (default 1024)\n"
        "      --retries <n>        Retries per chunk, 0-20 (default 5)\n"
        "      --limit <KiB/s>      Global speed cap for this task, 0 = off\n"
        "      --proxy <spec>       HTTP proxy host:port, or socks5://[user:pass@]host:port\n"
        "      --cookie \"a=b; c=d\"  Cookie header for the request\n"
        "      --user <user:pass>   Basic/Digest/NTLM login for the server\n"
        "      --on-complete <act>  After success: shutdown | sleep | run:<command>\n"
        "      --resolve            Decode a netdisk share link with the resolver, then\n"
        "                           download every returned file\n"
        "      --resolve-only       Only list the resolved files (implies --resolve)\n"
        "      --resolver <cmd>     Resolver command (default: resolvers\\resolve.exe, or\n"
        "                           py/python + resolvers\\resolve.py next to the exe)\n"
        "      --password <p>       Share password passed to the resolver\n"
        "      --mirror <url>       Extra mirror of the same file, repeatable (same size,\n"
        "                           range-capable; segments spread across sources)\n"
        "      --post <action>      After success (repeatable): extract-audio | remux:mp4|mkv |\n"
        "                           transcode:mp4|mkv | archive | scan\n"
        "      --expect-sha256 <h>  Verify the SHA-256 of the result\n"
        "      --header \"K: V\"      Extra request header (repeatable, e.g. Referer)\n"
        "  -f, --force              Overwrite existing file / restart fresh\n"
        "      --auto-rename        On a name collision append \" (n)\" instead of failing\n"
        "  -q, --quiet              Hide live progress\n"
        "  -h, --help               Show this help\n"
        "      --check-update       Check GitHub for a newer release (exit 10 if found)\n"
        "      --update             Download and apply the latest release\n"
        "\n"
        "Media streams (auto-detected from the URL/content type):\n"
        "  HLS .m3u8 and DASH .mpd download their segments with <threads> parallel\n"
        "  connections, keep finished segments in <output>.parts and resume there.\n"
        "\n"
        "Serve mode (browser integration):\n"
        "      --port <n>           Local API port (default 8765, loopback only)\n"
        "      --dir <path>         Download directory (default: %USERPROFILE%\\Downloads)\n"
        "      --token <text>       Require token=<text> on every API call\n"
        "      --limit <KiB/s>      Default speed cap for API tasks, 0 = off\n"
        "  API: /api/ping, /api/probe, /api/download, /api/tasks, /api/tasks/<id>, .../cancel\n"
        "\n"
        "Exit codes:\n"
        "  0 ok   1 local error   2 output/state conflict   3 sha256 mismatch\n"
        "  5 network/server error   6 media protocol/segment error\n"
        "  10 update available   130 interrupted\n";
    std::cout << u;
}

int ClampInt(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }

bool HasHttpScheme(const std::wstring& url) {
    return url.rfind(L"http://", 0) == 0 || url.rfind(L"https://", 0) == 0;
}

bool HasDownloadScheme(const std::wstring& url) {
    return HasHttpScheme(url) || url.rfind(L"ftp://", 0) == 0 ||
           url.rfind(L"ftps://", 0) == 0;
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

// Post-download action: shutdown / sleep / run:<command>. The command form is
// waited for so scripts finish before the process exits; shutdown and sleep
// are fire-and-forget (shutdown supports `shutdown /a` during its 60 s delay).
bool RunOnComplete(const std::wstring& spec) {
    std::wstring cmdline;
    bool waitForExit = false;
    if (spec == L"shutdown") {
        cmdline = L"shutdown.exe /s /t 60";
        std::cout << "[Lensing] System will shut down in 60 seconds (run \"shutdown /a\" to cancel).\n";
    } else if (spec == L"sleep") {
        cmdline = L"rundll32.exe powrprof.dll,SetSuspendState 0,1,0";
        std::cout << "[Lensing] Suspending the system...\n";
    } else if (spec.rfind(L"run:", 0) == 0) {
        cmdline = L"cmd.exe /c " + spec.substr(4);
        waitForExit = true;
    } else {
        return false;
    }
    std::vector<wchar_t> buf(cmdline.begin(), cmdline.end());
    buf.push_back(L'\0');
    STARTUPINFOW si{};
    si.cb = sizeof(si);
    PROCESS_INFORMATION pi{};
    if (!CreateProcessW(nullptr, buf.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr,
                        nullptr, &si, &pi)) {
        std::cerr << "[Lensing] ERROR: cannot start on-complete action\n";
        return false;
    }
    if (waitForExit) WaitForSingleObject(pi.hProcess, INFINITE);
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return true;
}

int RunMain(int argc, wchar_t** argv) {
    if (argc >= 2 && std::wstring(argv[1]) == L"grab") return tg::RunGrabCli(argc, argv);
    std::wstring url;
    std::wstring output;
    int threads = 8;
    int threadsMin = 0;
    int threadsMax = 0;
    int chunkKiB = 0;
    int retries = 5;
    int limitKiB = 0;
    std::string expectSha;
    bool force = false;
    bool quiet = false;
    bool autoRename = false;
    std::wstring proxy;
    std::string cookieVal;
    std::wstring authUser, authPass;
    std::wstring onComplete;
    tg::HeaderList extraHeaders;
    std::vector<std::wstring> mirrors;
    std::vector<tg::PostAction> postActions;
    bool serveMode = false;
    bool resolveShare = false;
    bool resolveOnly = false;
    std::string resolverCmd;
    std::string sharePassword;
    int startIndex = 1;
    if (argc >= 2 && std::wstring(argv[1]) == L"resolve") {
        resolveShare = resolveOnly = true;
        startIndex = 2;
    }
    bool checkUpdate = false;
    bool applyUpdate = false;
    int servePort = 8765;
    std::wstring serveDir;
    std::string apiToken;

    for (int i = startIndex; i < argc; ++i) {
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
                std::cerr << "[Lensing] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
        } else if (key == L"-t" || key == L"--threads") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[Lensing] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            threads = ClampInt(_wtoi(v.c_str()), 1, 32);
        } else if (key == L"--threads-min") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[Lensing] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            threadsMin = ClampInt(_wtoi(v.c_str()), 1, 32);
        } else if (key == L"--threads-max") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[Lensing] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            threadsMax = ClampInt(_wtoi(v.c_str()), 1, 32);
        } else if (key == L"-c" || key == L"--chunk-size") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[Lensing] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            chunkKiB = ClampInt(_wtoi(v.c_str()), 0, 65536);
        } else if (key == L"--retries") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[Lensing] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            retries = ClampInt(_wtoi(v.c_str()), 0, 20);
        } else if (key == L"--limit") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[Lensing] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            limitKiB = ClampInt(_wtoi(v.c_str()), 0, 1024 * 1024);
        } else if (key == L"--proxy") {
            if (!takeValue(proxy)) {
                std::cerr << "[Lensing] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
        } else if (key == L"--cookie") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[Lensing] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            cookieVal = util::W2U8(v);
            if (cookieVal.find_first_of("\r\n") != std::string::npos) {
                std::cerr << "[Lensing] ERROR: invalid cookie value\n";
                return 1;
            }
        } else if (key == L"--user") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[Lensing] ERROR: " << util::W2U8(key) << " needs user:pass\n";
                return 1;
            }
            size_t colon = v.find(L':');
            if (colon == std::wstring::npos || colon == 0) {
                std::cerr << "[Lensing] ERROR: --user expects \"user:pass\"\n";
                return 1;
            }
            authUser = v.substr(0, colon);
            authPass = v.substr(colon + 1);
        } else if (key == L"--on-complete") {
            if (!takeValue(onComplete)) {
                std::cerr << "[Lensing] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            bool ok = onComplete == L"shutdown" || onComplete == L"sleep" ||
                      (onComplete.rfind(L"run:", 0) == 0 && onComplete.size() > 4);
            if (!ok) {
                std::cerr << "[Lensing] ERROR: --on-complete expects shutdown | sleep | run:<cmd>\n";
                return 1;
            }
        } else if (key == L"--resolve") {
            resolveShare = true;
        } else if (key == L"--resolve-only") {
            resolveShare = resolveOnly = true;
        } else if (key == L"--resolver") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[Lensing] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            resolverCmd = util::W2U8(v);
            if (resolverCmd.find_first_of("\r\n") != std::string::npos) {
                std::cerr << "[Lensing] ERROR: invalid resolver command\n";
                return 1;
            }
        } else if (key == L"--password") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[Lensing] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            sharePassword = util::W2U8(v);
            if (sharePassword.find_first_of("\r\n") != std::string::npos) {
                std::cerr << "[Lensing] ERROR: invalid share password\n";
                return 1;
            }
        } else if (key == L"--mirror") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[Lensing] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            if (v.rfind(L"http://", 0) != 0 && v.rfind(L"https://", 0) != 0) {
                std::cerr << "[Lensing] ERROR: --mirror expects an http(s) URL\n";
                return 1;
            }
            mirrors.push_back(v);
        } else if (key == L"--post") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[Lensing] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            tg::PostAction action;
            std::string perr;
            if (!tg::ParsePostAction(util::W2U8(v), action, perr)) {
                std::cerr << "[Lensing] ERROR: " << perr << "\n";
                return 1;
            }
            postActions.push_back(action);
        } else if (key == L"--token") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[Lensing] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            apiToken = util::W2U8(v);
            if (apiToken.find_first_of("\r\n") != std::string::npos) {
                std::cerr << "[Lensing] ERROR: invalid token\n";
                return 1;
            }
        } else if (key == L"--expect-sha256") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[Lensing] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            expectSha = util::ToLower(util::W2U8(v));
        } else if (key == L"--header") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[Lensing] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            std::string herr;
            if (!ParseHeaderArg(v, extraHeaders, herr)) {
                std::cerr << "[Lensing] ERROR: " << herr << "\n";
                return 1;
            }
        } else if (key == L"--port") {
            std::wstring v;
            if (!takeValue(v)) {
                std::cerr << "[Lensing] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
            servePort = ClampInt(_wtoi(v.c_str()), 1, 65535);
        } else if (key == L"--dir") {
            if (!takeValue(serveDir)) {
                std::cerr << "[Lensing] ERROR: " << util::W2U8(key) << " needs a value\n";
                return 1;
            }
        } else if (key == L"-f" || key == L"--force") {
            force = true;
        } else if (key == L"--auto-rename") {
            autoRename = true;
        } else if (key == L"-q" || key == L"--quiet") {
            quiet = true;
        } else if (!key.empty() && key[0] == L'-') {
            std::cerr << "[Lensing] ERROR: unknown option " << util::W2U8(key) << "\n\n";
            PrintUsage();
            return 1;
        } else if (key == L"serve" && !serveMode && url.empty()) {
            serveMode = true;
        } else if (url.empty() && !serveMode) {
            url = key;
        } else {
            std::cerr << "[Lensing] ERROR: unexpected argument " << util::W2U8(key) << "\n";
            return 1;
        }
    }

    if ((threadsMin > 0) != (threadsMax > 0) ||
        (threadsMin > 0 && threadsMax < threadsMin)) {
        std::cerr << "[Lensing] ERROR: --threads-min/--threads-max must both be set and "
                     "max >= min\n";
        return 1;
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
        std::wstring zip = dir + L"Lensing-update-" + util::U82W(info.latestVersion) + L".zip";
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
        std::cout << "更新包已准备，程序退出后自动替换；请重新运行 lensing。\n";
        return 0;
    }

    if (serveMode) {
        tg::HttpClient http;
        std::string err;
        if (!http.Init(err, proxy)) {
            std::cerr << "[Lensing] ERROR: " << err << "\n";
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
        so.proxy = proxy;
        so.postActions = postActions;
        return tg::RunApiServer(http, so);
    }

    if (url.empty()) {
        PrintUsage();
        return 1;
    }

    // Wildcard batch: "img_[001-200].png" expands into 200 URLs.
    std::vector<std::wstring> urls;
    {
        std::vector<std::wstring> expanded = util::ExpandUrlPattern(url);
        if (!expanded.empty()) {
            if (!output.empty()) {
                std::cerr << "[Lensing] ERROR: --output cannot be combined with a wildcard URL\n";
                return 1;
            }
            urls = std::move(expanded);
        } else {
            urls.push_back(url);
        }
    }
    for (const auto& u : urls) {
        if (!HasDownloadScheme(u)) {
            std::cerr << "[Lensing] ERROR: URL must start with http(s):// or ftp(s)://\n";
            return 1;
        }
    }

    std::wstring outDir = std::filesystem::path(output).parent_path().wstring();
    if (!output.empty() && !outDir.empty()) {
        std::error_code ec;
        if (!std::filesystem::exists(outDir, ec)) {
            std::cerr << "[Lensing] ERROR: output directory does not exist: " << util::W2U8(outDir)
                      << "\n";
            return 1;
        }
    }

    tg::PrintLine("[Lensing] " + std::string(tg::kVersion) + " - segmented downloader");

    tg::HttpClient http;
    std::string err;
    if (!http.Init(err, proxy)) {
        std::cerr << "[Lensing] ERROR: " << err << "\n";
        return 1;
    }
    http.SetAuth(authUser, authPass);

    if (!cookieVal.empty()) extraHeaders.emplace_back("Cookie", cookieVal);

    auto makeOptions = [&](const std::wstring& u, const std::wstring& outPath) {
        tg::DownloadOptions opt;
        opt.url = u;
        opt.urlUtf8 = util::W2U8(u);
        opt.outputPath = outPath;
        opt.outputDir = std::filesystem::current_path().wstring();
        opt.threads = threads;
        opt.threadsMin = threadsMin;
        opt.threadsMax = threadsMax;
        opt.chunkSize = (uint64_t)chunkKiB * 1024;
        opt.retries = retries;
        opt.limitBytesPerSec = (uint64_t)limitKiB * 1024;
        opt.proxy = proxy;
        opt.force = force;
        opt.autoRename = autoRename;
        opt.quiet = quiet;
        opt.extraHeaders = extraHeaders;
        opt.mirrors = mirrors;
        opt.ftpUser = authUser;
        opt.ftpPass = authPass;
        return opt;
    };

    auto runPost = [&](const tg::DownloadResult& r) {
        if (!r.ok || postActions.empty() || r.outputPath.empty()) return;
        tg::PostOutcome po = tg::RunPostActions(postActions, r.outputPath, force);
        for (const auto& n : po.notes) std::cout << "[Lensing] Note: " << n << "\n";
        for (const auto& w : po.warnings) std::cerr << "[Lensing] Warning: " << w << "\n";
    };

    if (resolveShare) {
        tg::resolver::Options ro;
        ro.cookie = cookieVal;
        ro.password = sharePassword;
        ro.command = resolverCmd;
        tg::resolver::Result rr = tg::resolver::Run(util::W2U8(url), ro);
        if (!rr.error.empty()) {
            std::cerr << "[Lensing] ERROR: " << rr.error << "\n";
            return 1;
        }
        if (!rr.handled) {
            std::cerr << "[Lensing] ERROR: 解析器未处理该链接（UNHANDLED）\n";
            return 2;
        }
        if (!rr.note.empty()) tg::PrintLine("[Lensing] Note: " + rr.note);
        tg::PrintLine("[Lensing] Resolver: " + std::to_string(rr.files.size()) + " file(s)");
        for (size_t i = 0; i < rr.files.size(); ++i) {
            const auto& f = rr.files[i];
            std::string name = !f.filename.empty() ? f.filename : f.url;
            std::string line = "[Lensing]   " + std::to_string(i + 1) + ". " + name;
            if (f.size) line += " (" + util::FormatBytes(f.size) + ")";
            tg::PrintLine(line);
        }
        if (resolveOnly) return 0;
        if (rr.files.size() > 1 && !output.empty()) {
            std::cerr << "[Lensing] ERROR: -o/--output 只适用于单文件解析结果\n";
            return 1;
        }

        auto setHeader = [](tg::HeaderList& hs, const char* name, const std::string& value) {
            if (value.empty()) return;
            std::string want = util::ToLower(name);
            hs.erase(std::remove_if(hs.begin(), hs.end(),
                                    [&](const auto& h) {
                                        return util::ToLower(h.first) == want;
                                    }),
                     hs.end());
            hs.emplace_back(name, value);
        };

        int failures = 0;
        int lastRc = 5;
        std::string lastSha;
        for (size_t i = 0; i < rr.files.size(); ++i) {
            const auto& f = rr.files[i];
            std::wstring outPath;
            if (!output.empty())
                outPath = output;
            else if (!f.filename.empty())
                outPath = util::SanitizeFileName(util::U82W(f.filename));

            tg::DownloadOptions opt = makeOptions(util::U82W(f.url), outPath);
            opt.mirrors.clear();  // mirrors describe the share URL, not this file
            setHeader(opt.extraHeaders, "Referer", f.referer);
            setHeader(opt.extraHeaders, "Cookie", f.cookie);
            setHeader(opt.extraHeaders, "User-Agent", f.userAgent);

            tg::Downloader dl(http, opt);
            tg::DownloadResult result = dl.Run();
            if (!result.ok) {
                ++failures;
                lastRc = result.exitCode ? result.exitCode : 5;
                std::cerr << "[Lensing] ERROR: " << result.error << "\n";
                continue;
            }
            tg::PrintLine("[Lensing] Saved: " + util::W2U8(result.outputPath));
            if (!result.note.empty()) tg::PrintLine("[Lensing] Note: " + result.note);
            if (!result.sha256Hex.empty()) lastSha = result.sha256Hex;
            runPost(result);
        }
        if (failures) return lastRc;
        if (!expectSha.empty() && rr.files.size() == 1) {
            if (util::ToLower(lastSha) != expectSha) {
                std::cerr << "[Lensing] ERROR: SHA-256 mismatch (expected " << expectSha << ")\n";
                return 3;
            }
            tg::PrintLine("[Lensing] SHA-256 verified OK");
        }
        if (!onComplete.empty()) RunOnComplete(onComplete);
        return 0;
    }

    if (urls.size() > 1) {
        tg::PrintLine("[Lensing] Batch: " + std::to_string(urls.size()) + " URLs (wildcard)");
        int failures = 0;
        int lastRc = 5;
        int index = 0;
        for (const auto& u : urls) {
            ++index;
            tg::PrintLine("[Lensing] (" + std::to_string(index) + "/" +
                          std::to_string(urls.size()) + ") " + util::W2U8(u));
            tg::Downloader dl(http, makeOptions(u, L""));
            tg::DownloadResult result = dl.Run();
            if (!result.ok) {
                ++failures;
                lastRc = result.exitCode ? result.exitCode : 5;
                std::cerr << "[Lensing] ERROR: " << result.error << "\n";
                continue;
            }
            tg::PrintLine("[Lensing] Saved: " + util::W2U8(result.outputPath) + " (" +
                          util::FormatBytes(result.size) + ")");
            if (!result.note.empty()) tg::PrintLine("[Lensing] Note: " + result.note);
            runPost(result);
        }
        tg::PrintLine("[Lensing] Batch done: " + std::to_string((int)urls.size() - failures) + "/" +
                      std::to_string(urls.size()) + " ok");
        if (failures) return lastRc;
        if (!onComplete.empty()) RunOnComplete(onComplete);
        return 0;
    }

    tg::PrintLine("[Lensing] URL: " + util::W2U8(urls[0]));
    tg::Downloader dl(http, makeOptions(urls[0], output));
    tg::DownloadResult result = dl.Run();

    if (!result.ok) {
        std::cerr << "[Lensing] ERROR: " << result.error << "\n";
        return result.exitCode;
    }

    tg::PrintLine("[Lensing] Saved: " + util::W2U8(result.outputPath));
    if (!result.note.empty()) tg::PrintLine("[Lensing] Note: " + result.note);
    runPost(result);
    {
        char buf[256];
        snprintf(buf, sizeof(buf), "[Lensing] Size: %llu bytes (%s)",
                 (unsigned long long)result.size, util::FormatBytes(result.size).c_str());
        tg::PrintLine(buf);
        double avg = result.seconds > 0.001 ? (double)result.size / result.seconds : 0.0;
        snprintf(buf, sizeof(buf), "[Lensing] Time: %s, average %s",
                 util::FormatDuration(result.seconds).c_str(), util::FormatSpeed(avg).c_str());
        tg::PrintLine(buf);
    }
    if (!result.sha256Hex.empty()) tg::PrintLine("SHA-256: " + result.sha256Hex);

    if (!expectSha.empty()) {
        std::string got = util::ToLower(result.sha256Hex);
        if (got != expectSha) {
            std::cerr << "[Lensing] ERROR: SHA-256 mismatch (expected " << expectSha << ")\n";
            return 3;
        }
        tg::PrintLine("[Lensing] SHA-256 verified OK");
    }
    if (!onComplete.empty()) RunOnComplete(onComplete);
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
