#include "segdl.h"

#include <windows.h>

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cstdio>
#include <cwctype>
#include <filesystem>
#include <fstream>
#include <mutex>
#include <set>
#include <thread>
#include <vector>

#include "sha256.h"
#include "util.h"

namespace fs = std::filesystem;

namespace tg {
namespace {

constexpr wchar_t kPartsSuffix[] = L".parts";

fs::path PartsDirOf(const std::wstring& finalPath) {
    return fs::path(finalPath + kPartsSuffix);
}

fs::path SegFileOf(const fs::path& dir, size_t i) {
    wchar_t name[32];
    swprintf(name, 32, L"seg_%05zu.bin", i);
    return dir / name;
}

std::string FingerprintHex(const std::string& s) {
    Sha256 h;
    h.Update(s.data(), s.size());
    return h.FinalHex();
}

// ---- Segment cache state --------------------------------------------------
// state.txt (written before the first segment, temp+rename):
//   v1
//   fp <sha256 of the plan fingerprint>
//   count <segment count>
//   init <0|1>
// A completed segment is a seg_NNNNN.bin that was renamed from .tmp after a
// successful write, so its existence alone means "complete".
bool ReadState(const fs::path& dir, const std::string& fp, size_t count, bool hasInit) {
    std::ifstream f(dir / "state.txt");
    if (!f) return false;
    std::string line;
    std::getline(f, line);
    if (line != "v1") return false;
    std::getline(f, line);
    if (line != "fp " + fp) return false;
    std::getline(f, line);
    if (line != "count " + std::to_string(count)) return false;
    std::getline(f, line);
    if (line != std::string("init ") + (hasInit ? "1" : "0")) return false;
    return true;
}

bool WriteState(const fs::path& dir, const std::string& fp, size_t count, bool hasInit) {
    fs::path tmp = dir / "state.txt.tmp";
    {
        std::ofstream f(tmp, std::ios::binary | std::ios::trunc);
        if (!f) return false;
        f << "v1\n";
        f << "fp " << fp << "\n";
        f << "count " << count << "\n";
        f << "init " << (hasInit ? 1 : 0) << "\n";
        f.flush();
        if (!f) return false;
    }
    std::error_code ec;
    fs::rename(tmp, dir / "state.txt", ec);
    if (ec) {
        fs::remove(dir / "state.txt", ec);
        ec.clear();
        fs::rename(tmp, dir / "state.txt", ec);
    }
    return !ec;
}

bool WriteFileAtomic(const fs::path& target, const std::vector<unsigned char>& data) {
    fs::path tmp = target;
    tmp += L".tmp";
    {
        std::ofstream f(tmp, std::ios::binary | std::ios::trunc);
        if (!f) return false;
        if (!data.empty())
            f.write((const char*)data.data(), (std::streamsize)data.size());
        f.flush();
        if (!f) return false;
    }
    std::error_code ec;
    fs::rename(tmp, target, ec);
    if (ec) {
        fs::remove(target, ec);
        ec.clear();
        fs::rename(tmp, target, ec);
    }
    return !ec;
}

bool CopyFileInto(std::ofstream& out, const fs::path& src, std::vector<char>& buf) {
    std::ifstream in(src, std::ios::binary);
    if (!in) return false;
    while (in) {
        in.read(buf.data(), (std::streamsize)buf.size());
        std::streamsize n = in.gcount();
        if (n > 0) out.write(buf.data(), n);
        if (!out) return false;
    }
    return in.eof();
}

// ---- Output name reservation (shared by HLS and DASH) ---------------------
std::mutex g_nameMutex;
std::set<std::wstring> g_reservedNames;

std::wstring NameKey(const fs::path& p) {
    std::wstring s = p.wstring();
    std::transform(s.begin(), s.end(), s.begin(),
                   [](wchar_t c) { return (wchar_t)std::towlower(c); });
    return s;
}

std::wstring ReserveName(const fs::path& p) {
    std::lock_guard<std::mutex> lk(g_nameMutex);
    std::error_code ec;
    if (fs::exists(p, ec) || fs::exists(fs::path(p.wstring() + L".tgstate"), ec)) return L"";
    std::wstring key = NameKey(p);
    if (g_reservedNames.count(key)) return L"";
    g_reservedNames.insert(key);
    return key;
}

}  // namespace

void ReleaseMediaOutput(const std::wstring& key) {
    if (key.empty()) return;
    std::lock_guard<std::mutex> lk(g_nameMutex);
    g_reservedNames.erase(key);
}

bool ResolveMediaOutput(const DownloadOptions& opt, const std::wstring& defaultExt,
                        std::wstring& out, std::wstring& reservation, int& exitCode,
                        std::string& err) {
    exitCode = 0;
    if (!opt.outputPath.empty()) {
        std::error_code ec;
        if (fs::exists(opt.outputPath, ec) && !opt.force) {
            err = "output file already exists (use --force to overwrite)";
            exitCode = 2;
            return false;
        }
        out = opt.outputPath;
        reservation = ReserveName(fs::path(out));
        return true;
    }
    std::wstring name = util::FileNameFromUrl(opt.url);
    std::string n = util::ToLower(util::W2U8(name));
    size_t dot = n.rfind('.');
    if (dot != std::string::npos) name = name.substr(0, dot);
    name += defaultExt;
    fs::path dir = opt.outputDir.empty() ? fs::current_path() : fs::path(opt.outputDir);
    fs::path desired = dir / name;
    std::wstring reserved = ReserveName(desired);
    if (reserved.empty()) {
        if (!opt.autoRename) {
            err = "output file already exists (use --force to overwrite)";
            exitCode = 2;
            return false;
        }
        std::wstring stem = desired.stem().wstring();
        std::wstring ext = desired.extension().wstring();
        for (int i = 1; i < 1000 && reserved.empty(); ++i) {
            fs::path candidate = dir / (stem + L" (" + std::to_wstring(i) + L")" + ext);
            reserved = ReserveName(candidate);
            if (!reserved.empty()) desired = candidate;
        }
        if (reserved.empty()) {
            err = "cannot allocate an output file name";
            return false;
        }
    }
    out = desired.wstring();
    reservation = reserved;
    return true;
}

bool DownloadSegmentSet(
    HttpClient& http, const DownloadOptions& opt, const SegmentSetOptions& set,
    std::atomic<bool>& cancel,
    const std::function<bool(const SegmentSpec&, std::vector<unsigned char>&,
                             std::string&)>& fetch,
    SegmentSetResult& result) {
    (void)http;
    result = SegmentSetResult{};
    result.totalSegments = set.segments.size();
    const fs::path dir = PartsDirOf(set.finalPath);
    const std::string fp = FingerprintHex(set.fingerprint);
    const bool hasInit = !set.init.url.empty();
    std::error_code ec;

    bool reuse = !opt.force && ReadState(dir, fp, set.segments.size(), hasInit);
    if (!reuse) {
        fs::remove_all(dir, ec);
        ec.clear();
        fs::create_directories(dir, ec);
        if (ec) {
            result.error = "cannot create segment cache directory: " + ec.message();
            return false;
        }
        WriteState(dir, fp, set.segments.size(), hasInit);
    }

    std::atomic<uint64_t> done(0);
    std::atomic<uint64_t> est(set.estimate);
    std::atomic<bool> abort(false);
    std::mutex errMutex;
    std::string firstError;
    auto fail = [&](const std::string& msg) {
        {
            std::lock_guard<std::mutex> lk(errMutex);
            if (firstError.empty()) firstError = msg;
        }
        abort.store(true);
    };
    auto report = [&]() {
        if (opt.onProgress) opt.onProgress(done.load(), est.load());
    };

    // ---- Init segment (EXT-X-MAP / DASH initialization) --------------------
    if (hasInit && !cancel.load()) {
        fs::path initFile = dir / "init.bin";
        if (fs::exists(initFile, ec) && !ec) {
            done += (uint64_t)fs::file_size(initFile, ec);
        } else {
            std::vector<unsigned char> data;
            std::string ferr;
            bool ok = false;
            const int attempts = std::max(1, set.retries + 1);
            for (int a = 0; a < attempts && !cancel.load(); ++a) {
                if (fetch(set.init, data, ferr)) {
                    ok = true;
                    break;
                }
                if (a + 1 < attempts) {
                    const int delay = std::min(2000, 300 * (a + 1));
                    for (int ms = 0; ms < delay && !cancel.load(); ms += 50)
                        std::this_thread::sleep_for(std::chrono::milliseconds(50));
                }
            }
            if (!ok) {
                result.cancelled = cancel.load();
                result.error = result.cancelled
                                   ? "interrupted; downloaded segments are kept, run again to resume"
                                   : "init segment failed: " + ferr;
                return false;
            }
            if (!WriteFileAtomic(initFile, data)) {
                result.error = "cannot write init segment to the cache";
                return false;
            }
            done += data.size();
        }
        report();
    }
    if (cancel.load()) {
        result.cancelled = true;
        result.error = "interrupted; downloaded segments are kept, run again to resume";
        return false;
    }

    // ---- Media segments ----------------------------------------------------
    const size_t n = set.segments.size();
    std::atomic<size_t> next(0);
    std::atomic<size_t> resumed(0);
    int workers = std::min<int>(16, std::max(1, set.concurrency));
    workers = std::min<int>(workers, std::max<int>(1, (int)n));

    auto workerFn = [&]() {
        for (;;) {
            if (cancel.load() || abort.load()) return;
            const size_t i = next.fetch_add(1);
            if (i >= n) return;
            const fs::path seg = SegFileOf(dir, i);
            std::error_code e2;
            if (fs::exists(seg, e2) && fs::is_regular_file(seg, e2)) {
                uint64_t sz = (uint64_t)fs::file_size(seg, e2);
                if (!e2) {
                    done += sz;
                    resumed.fetch_add(1);
                    report();
                    continue;
                }
            }
            std::vector<unsigned char> data;
            std::string ferr;
            bool ok = false;
            const int attempts = std::max(1, set.retries + 1);
            for (int a = 0; a < attempts; ++a) {
                if (cancel.load() || abort.load()) return;
                if (fetch(set.segments[i], data, ferr)) {
                    ok = true;
                    break;
                }
                if (a + 1 < attempts) {
                    const int delay = std::min(2000, 300 * (a + 1));
                    for (int ms = 0; ms < delay; ms += 50) {
                        if (cancel.load() || abort.load()) return;
                        std::this_thread::sleep_for(std::chrono::milliseconds(50));
                    }
                }
            }
            if (!ok) {
                if (!cancel.load())
                    fail("segment " + std::to_string(i) + " failed: " + ferr);
                return;
            }
            if (!WriteFileAtomic(seg, data)) {
                fail("cannot write segment " + std::to_string(i) + " to the cache");
                return;
            }
            if (est.load() == 0) {
                uint64_t guess = (uint64_t)data.size() *
                                 (uint64_t)(n + (hasInit ? 1 : 0));
                est.store(guess);
            }
            done += data.size();
            report();
        }
    };

    std::vector<std::thread> threads;
    threads.reserve((size_t)workers);
    for (int i = 0; i < workers; ++i) threads.emplace_back(workerFn);
    for (auto& t : threads) t.join();
    result.resumedSegments = resumed.load();

    if (cancel.load()) {
        result.cancelled = true;
        result.error = "interrupted; downloaded segments are kept, run again to resume";
        return false;
    }
    if (abort.load()) {
        result.error = firstError.empty() ? "segment download failed" : firstError;
        return false;
    }

    // ---- Assemble in order ------------------------------------------------
    fs::path tmp = fs::path(set.finalPath + L".tmp");
    {
        std::ofstream out(tmp, std::ios::binary | std::ios::trunc);
        if (!out) {
            result.error = "cannot create output file";
            return false;
        }
        std::vector<char> buf(1 << 20);
        if (hasInit && !CopyFileInto(out, dir / "init.bin", buf)) {
            result.error = "cached init segment is unreadable";
            return false;
        }
        for (size_t i = 0; i < n; ++i) {
            if (cancel.load()) {
                result.cancelled = true;
                result.error =
                    "interrupted; downloaded segments are kept, run again to resume";
                out.close();
                fs::remove(tmp, ec);
                return false;
            }
            if (!CopyFileInto(out, SegFileOf(dir, i), buf)) {
                result.error = "cached segment " + std::to_string(i) + " is incomplete";
                return false;
            }
        }
        out.flush();
        if (!out) {
            result.error = "failed to flush output file";
            return false;
        }
    }
    ec.clear();
    fs::rename(tmp, set.finalPath, ec);
    if (ec) {
        fs::remove(set.finalPath, ec);
        ec.clear();
        fs::rename(tmp, set.finalPath, ec);
    }
    if (ec) {
        result.error = "cannot finalize output file";
        return false;
    }
    fs::remove_all(dir, ec);
    result.ok = true;
    result.bytes = done.load();
    if (opt.onProgress) opt.onProgress(result.bytes, result.bytes);
    return true;
}

}  // namespace tg
