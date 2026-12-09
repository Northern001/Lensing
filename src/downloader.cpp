#include "downloader.h"

#include <windows.h>

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cstdio>
#include <deque>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <mutex>
#include <thread>
#include <vector>

#include "progress.h"
#include "filename.h"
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
//   c12;            <- one completed-chunk record per line (';' terminator so
//   c13;               a line torn by a crash is simply ignored)
// ---------------------------------------------------------------------------

constexpr const char* kStateMagic = "TGSTATE 1";

enum class StateStatus { None, Valid, Mismatch, Corrupt };

struct StateData {
    StateStatus status = StateStatus::None;
    std::string error;
    std::vector<uint64_t> done;
};

std::wstring StatePathOf(const std::wstring& out) { return out + L".tgstate"; }

// Append " (n)" before the extension until neither the file nor its resume
// state exists (serve mode uses this to avoid clobbering earlier downloads).
fs::path UniquePath(const fs::path& desired) {
    std::error_code ec;
    auto taken = [&](const fs::path& p) {
        return fs::exists(p, ec) || fs::exists(fs::path(p.wstring() + L".tgstate"), ec);
    };
    if (!taken(desired)) return desired;
    fs::path dir = desired.parent_path();
    std::wstring stem = desired.stem().wstring();
    std::wstring ext = desired.extension().wstring();
    for (int i = 1; i < 1000; ++i) {
        fs::path candidate = dir / (stem + L" (" + std::to_wstring(i) + L")" + ext);
        if (!taken(candidate)) return candidate;
    }
    return desired;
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

bool WriteStateHeader(const std::wstring& path, const std::string& urlUtf8, uint64_t size,
                      uint64_t chunkSize, uint64_t chunkCount) {
    std::ofstream out(fs::path(path), std::ios::binary | std::ios::trunc);
    if (!out) return false;
    out << kStateMagic << "\n";
    out << "url " << urlUtf8 << "\n";
    out << "size " << size << "\n";
    out << "chunk " << chunkSize << "\n";
    out << "count " << chunkCount << "\n";
    out.flush();
    return (bool)out;
}

}  // namespace

Downloader::Downloader(HttpClient& http, DownloadOptions opt)
    : http_(http), opt_(std::move(opt)) {}

DownloadResult Downloader::Run() {
    DownloadResult res;
    EnsureCtrlHandler();
    cancel_.store(false);
    std::atomic<bool>& abortFlag = cancel_;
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
        line += pr.rangeSupported ? ", ranges supported" : ", ranges not supported";
        if (pr.hasSize)
            line += ", size " + util::FormatBytes(pr.size);
        else
            line += ", size unknown";
        PrintLine(line);
    }

    // Resolve the output name: explicit -o wins, otherwise derive from the
    // response (Content-Disposition > final URL > original URL > Content-Type).
    std::wstring resolvedPath = opt_.outputPath;
    if (resolvedPath.empty()) {
        std::wstring name =
            filename::Choose(opt_.url, pr.finalUrl, pr.contentDisposition, pr.contentType);
        fs::path p = opt_.outputDir.empty() ? fs::path(name) : fs::path(opt_.outputDir) / name;
        if (opt_.autoRename) p = UniquePath(p);
        resolvedPath = p.wstring();
        PrintLine("[TurboGet] File: " + util::W2U8(resolvedPath));
    }
    res.outputPath = resolvedPath;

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
    const uint64_t chunkSize = opt_.chunkSize;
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
        if (!WriteStateHeader(statePathW, opt_.urlUtf8, size, chunkSize, chunkCount)) {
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

    std::deque<uint64_t> queue;
    for (uint64_t i = 0; i < chunkCount; ++i)
        if (!doneFlag[(size_t)i]) queue.push_back(i);

    int workers = (int)std::min<uint64_t>((uint64_t)std::max(1, opt_.threads),
                                          std::max<uint64_t>(1, (uint64_t)queue.size()));
    {
        char buf[256];
        snprintf(buf, sizeof(buf), "[TurboGet] Plan: %llu chunks x %s, %d connections",
                 (unsigned long long)chunkCount, util::FormatBytes(chunkSize).c_str(), workers);
        PrintLine(buf);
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

    g_cancelPtr = &abortFlag;

    auto worker = [&]() {
        std::fstream file(outPath, std::ios::in | std::ios::out | std::ios::binary);
        if (!file) {
            setFatal("cannot open output file for writing");
            return;
        }
        for (;;) {
            if (abortFlag.load() || fatalFlag.load()) return;
            uint64_t idx = 0;
            {
                std::lock_guard<std::mutex> lk(queueMutex);
                if (queue.empty()) return;
                idx = queue.front();
                queue.pop_front();
            }
            const uint64_t start = idx * chunkSize;
            const uint64_t end = std::min(start + chunkSize, size) - 1;

            bool chunkOk = false;
            std::string lastErr = "unknown error";
            for (int attempt = 0; attempt <= opt_.retries; ++attempt) {
                if (abortFlag.load() || fatalFlag.load()) return;
                if (attempt > 0) {
                    int delayMs = 300 << std::min(attempt - 1, 4);
                    for (int ms = 0; ms < delayMs; ms += 50) {
                        if (abortFlag.load() || fatalFlag.load()) return;
                        std::this_thread::sleep_for(std::chrono::milliseconds(50));
                    }
                }
                uint64_t written = 0;
                bool writeFailed = false;
                std::string err;
                bool ok = http_.FetchRange(
                    opt_.url, start, end,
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
                        return true;
                    },
                    abortFlag, err, opt_.extraHeaders);
                if (ok) {
                    chunkOk = true;
                    break;
                }
                if (written > 0) bytesDone.fetch_sub(written);
                lastErr = err;
                if (writeFailed) {
                    setFatal("local write error: " + err);
                    return;
                }
                if (abortFlag.load() || fatalFlag.load()) return;
            }
            if (!chunkOk) {
                if (abortFlag.load() || fatalFlag.load()) return;
                setFatal("chunk " + std::to_string(idx) + " failed after " +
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
                stateOut << 'c' << idx << ";\n";
                stateOut.flush();
                if (!stateOut) {
                    setFatal("failed to persist resume state");
                    return;
                }
            }
            chunksDone.fetch_add(1);
        }
    };

    Progress prog(opt_.quiet);
    prog.SetTotal(size);
    if (opt_.onProgress) opt_.onProgress(doneBytes, size);

    std::atomic<int> running{workers};
    std::vector<std::thread> pool;
    pool.reserve((size_t)workers);
    for (int i = 0; i < workers; ++i) {
        pool.emplace_back([&]() {
            worker();
            running.fetch_sub(1);
        });
    }
    while (running.load() > 0) {
        prog.Tick(bytesDone.load());
        if (opt_.onProgress) opt_.onProgress(bytesDone.load(), size);
        std::this_thread::sleep_for(std::chrono::milliseconds(100));
    }
    for (auto& th : pool) th.join();
    g_cancelPtr = nullptr;
    prog.Finish(bytesDone.load());
    if (opt_.onProgress) opt_.onProgress(bytesDone.load(), size);

    stateOut.flush();
    stateOut.close();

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
