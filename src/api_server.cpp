#include "api_server.h"

#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cstdio>
#include <filesystem>
#include <map>
#include <memory>
#include <mutex>
#include <set>

#include <sstream>
#include <string>
#include <thread>
#include <vector>

#include "downloader.h"
#include "mux.h"
#include "sha256.h"
#include "util.h"
#include "version.h"

namespace fs = std::filesystem;

namespace tg {
namespace {

constexpr int kStateQueued = 0;
constexpr int kStateRunning = 1;
constexpr int kStateDone = 2;
constexpr int kStateError = 3;
constexpr int kStateCancelled = 4;

std::string StateName(int s) {
    switch (s) {
        case kStateQueued: return "queued";
        case kStateRunning: return "running";
        case kStateDone: return "done";
        case kStateError: return "error";
        case kStateCancelled: return "cancelled";
        default: return "unknown";
    }
}

std::string JsonEscape(const std::string& s) {
    std::string out;
    out.reserve(s.size() + 8);
    for (unsigned char c : s) {
        switch (c) {
            case '"': out += "\\\""; break;
            case '\\': out += "\\\\"; break;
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

std::string QueryDecode(std::string s) {
    for (char& c : s)
        if (c == '+') c = ' ';
    return util::UrlDecode(s);
}

using Params = std::map<std::string, std::vector<std::string>>;

Params ParseQuery(const std::string& qs) {
    Params p;
    size_t pos = 0;
    while (pos <= qs.size()) {
        size_t amp = qs.find('&', pos);
        std::string pair =
            qs.substr(pos, amp == std::string::npos ? std::string::npos : amp - pos);
        if (!pair.empty()) {
            size_t eq = pair.find('=');
            std::string k = QueryDecode(pair.substr(0, eq));
            std::string v = eq == std::string::npos ? std::string() : QueryDecode(pair.substr(eq + 1));
            p[k].push_back(v);
        }
        if (amp == std::string::npos) break;
        pos = amp + 1;
    }
    return p;
}

std::string GetParam(const Params& p, const std::string& key, const std::string& def = "") {
    auto it = p.find(key);
    if (it == p.end() || it->second.empty()) return def;
    return it->second.back();
}

bool IsHttpUrl(const std::string& url) {
    auto starts = [&](const char* p) {
        size_t n = strlen(p);
        return url.size() >= n && _strnicmp(url.c_str(), p, n) == 0;
    };
    return starts("http://") || starts("https://");
}

bool Truthy(const std::string& v) {
    std::string s = util::ToLower(v);
    return s == "1" || s == "true" || s == "yes";
}

// Builds extra request headers from repeated "header" params plus the
// "cookie" shorthand (the browser extension uses it to carry the signed-in
// session of the page that triggered the download).
HeaderList HeadersFromQuery(const Params& q) {
    HeaderList headers;
    auto hit = q.find("header");
    if (hit != q.end()) {
        for (const auto& raw : hit->second) {
            size_t colon = raw.find(':');
            if (colon == std::string::npos || colon == 0) continue;
            std::string name = raw.substr(0, colon);
            std::string value = raw.substr(colon + 1);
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
                value.find_first_of("\r\n") != std::string::npos)
                continue;
            headers.emplace_back(name, value);
        }
    }
    std::string cookie = GetParam(q, "cookie");
    if (!cookie.empty() && cookie.find_first_of("\r\n") == std::string::npos)
        headers.emplace_back("Cookie", cookie);
    return headers;
}

struct Task {
    int id = 0;
    std::string url;
    std::string audioUrl;        // optional second stream; merged with ffmpeg
    std::wstring requestedPath;  // explicit output= (absolute), empty -> derive
    std::string output;          // resolved full UTF-8 path (after the run)
    int threads = 8;
    int chunkKiB = 0;
    int retries = 5;
    bool force = false;
    uint64_t limitBytesPerSec = 0;  // aggregate speed cap for this task
    HeaderList headers;
    std::vector<PostAction> postActions;  // post= (or serve defaults)
    std::atomic<int> state{kStateQueued};
    std::atomic<uint64_t> done{0};
    std::atomic<uint64_t> total{0};
    std::atomic<bool> cancelRequested{false};
    std::mutex mtx;
    std::string message;
    std::string sha256;
    double seconds = 0.0;
    std::shared_ptr<Downloader> dl;
};

std::wstring DefaultDownloadDir() {
    wchar_t buf[MAX_PATH];
    DWORD n = GetEnvironmentVariableW(L"USERPROFILE", buf, MAX_PATH);
    if (n > 0) {
        fs::path p = fs::path(buf) / L"Downloads";
        std::error_code ec;
        if (fs::exists(p, ec)) return p.wstring();
    }
    return fs::current_path().wstring();
}

std::string TaskJson(const std::shared_ptr<Task>& t) {
    std::string message, sha;
    double seconds = 0.0;
    {
        std::lock_guard<std::mutex> lk(t->mtx);
        message = t->message;
        sha = t->sha256;
        seconds = t->seconds;
    }
    char buf[1024];
    snprintf(buf, sizeof(buf),
             "{\"id\":%d,\"url\":\"%s\",\"state\":\"%s\",\"done\":%llu,\"total\":%llu,"
             "\"seconds\":%.2f,\"sha256\":\"%s\",\"message\":\"%s\",\"output\":\"%s\"}",
             t->id, JsonEscape(t->url).c_str(), StateName(t->state.load()).c_str(),
             (unsigned long long)t->done.load(), (unsigned long long)t->total.load(), seconds,
             sha.c_str(), JsonEscape(message).c_str(), JsonEscape(t->output).c_str());
    return buf;
}

// ---- Paired video+audio downloads ----------------------------------------
// Output names are reserved process-wide while a pair task runs, so two
// concurrent "same title" tasks cannot race onto one file.
std::mutex g_pairMutex;
std::set<std::wstring> g_pairReserved;

std::wstring DerivePairBase(const std::string& url) {
    std::string s = url;
    size_t cut = s.find_first_of("?#");
    if (cut != std::string::npos) s.resize(cut);
    std::wstring name = fs::path(util::U82W(s)).filename().wstring();
    if (!name.empty()) {
        size_t dot = name.find_last_of(L'.');
        if (dot != std::wstring::npos && dot > 0) name.resize(dot);
    }
    if (name.empty()) name = L"video";
    return util::SanitizeFileName(name);
}

std::wstring ReservePairOutput(const std::wstring& dir, const std::wstring& requested,
                               const std::string& videoUrl, bool force, int id) {
    fs::path p;
    if (!requested.empty())
        p = requested;
    else
        p = fs::path(dir) / (DerivePairBase(videoUrl) + L".mp4");
    if (p.extension().empty())
        p += L".mp4";
    else if (util::ToLower(util::W2U8(p.extension())) != ".mp4")
        p.replace_extension(L".mp4");

    const std::wstring parent = p.parent_path().wstring();
    const std::wstring stem = p.stem().wstring();
    const std::wstring ext = p.extension().wstring();

    std::lock_guard<std::mutex> lk(g_pairMutex);
    for (int n = 0; n < 1000; ++n) {
        std::wstring name = stem + (n ? L" (" + std::to_wstring(n) + L")" : L"") + ext;
        std::wstring cand = parent.empty() ? name : parent + L"\\" + name;
        std::error_code ec;
        bool exists = fs::exists(cand, ec) || fs::exists(cand + L".tgstate", ec);
        if (exists && force && n == 0) {
            g_pairReserved.insert(cand);
            return cand;
        }
        if (!exists && g_pairReserved.count(cand) == 0) {
            g_pairReserved.insert(cand);
            return cand;
        }
    }
    std::wstring fallback =
        (parent.empty() ? L"" : parent + L"\\") + stem + L"_" + std::to_wstring(id) + ext;
    g_pairReserved.insert(fallback);
    return fallback;
}

void ReleasePairOutput(const std::wstring& path) {
    std::lock_guard<std::mutex> lk(g_pairMutex);
    g_pairReserved.erase(path);
}

class ApiServerImpl : public ApiServerHandle {
public:
    ApiServerImpl(HttpClient& http, ServeOptions opt) : http_(http), opt_(std::move(opt)) {}

    int Run();
    std::vector<ApiTaskSnapshot> Snapshot() override;
    bool Cancel(int id) override;
    bool Resume(int id) override;
    bool Start(int id) override;
    bool Remove(int id) override;

private:
    void HandleClient(SOCKET client);
    std::string HandleRequest(const std::string& method, const std::string& path,
                              const Params& q, int& status);
    int StartTask(const std::string& url, const Params& q);
    void RunTask(std::shared_ptr<Task> task, HeaderList headers, int threads,
                 uint64_t chunkSize, int retries, bool force);
    void RunPairTask(std::shared_ptr<Task> task, HeaderList headers, int threads,
                     uint64_t chunkSize, int retries, bool force);
    bool CancelTask(int id);
    bool ResumeTask(int id);
    void PumpQueue();
    std::shared_ptr<Task> FindTask(int id);

    HttpClient& http_;
    ServeOptions opt_;
    std::wstring dir_;
    std::mutex tasksMutex_;
    std::vector<std::shared_ptr<Task>> tasks_;
    int nextId_ = 1;
};

void SendAll(SOCKET s, const std::string& data) {
    size_t sent = 0;
    while (sent < data.size()) {
        int n = send(s, data.data() + sent, (int)(data.size() - sent), 0);
        if (n <= 0) return;
        sent += (size_t)n;
    }
}

void SendResponse(SOCKET s, int status, const std::string& body) {
    const char* reason = "OK";
    if (status == 204) reason = "No Content";
    else if (status == 400) reason = "Bad Request";
    else if (status == 404) reason = "Not Found";
    else if (status == 500) reason = "Internal Server Error";
    std::string head = "HTTP/1.1 " + std::to_string(status) + " " + reason + "\r\n";
    head += "Content-Type: application/json; charset=utf-8\r\n";
    head += "Content-Length: " + std::to_string(body.size()) + "\r\n";
    head += "Connection: close\r\n";
    head += "Access-Control-Allow-Origin: *\r\n";
    head += "Access-Control-Allow-Methods: GET, OPTIONS\r\n";
    head += "Access-Control-Allow-Headers: *\r\n";
    head += "\r\n";
    head += body;
    SendAll(s, head);
}

int ApiServerImpl::Run() {
    dir_ = opt_.downloadDir.empty() ? DefaultDownloadDir() : opt_.downloadDir;
    std::error_code ec;
    fs::create_directories(fs::path(dir_), ec);
    if (ec) {
        PrintLine("[TurboGet] ERROR: cannot create download directory: " + util::W2U8(dir_));
        return 1;
    }

    WSADATA wsa{};
    if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) {
        PrintLine("[TurboGet] ERROR: WSAStartup failed");
        return 1;
    }
    SOCKET listener = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (listener == INVALID_SOCKET) {
        PrintLine("[TurboGet] ERROR: socket() failed");
        WSACleanup();
        return 1;
    }
    int reuse = 1;
    setsockopt(listener, SOL_SOCKET, SO_REUSEADDR, (const char*)&reuse, sizeof(reuse));
    sockaddr_in addr{};
    addr.sin_family = AF_INET;
    addr.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    addr.sin_port = htons((u_short)opt_.port);
    if (bind(listener, (sockaddr*)&addr, sizeof(addr)) == SOCKET_ERROR) {
        PrintLine("[TurboGet] ERROR: port " + std::to_string(opt_.port) +
                  " is already in use (or blocked)");
        closesocket(listener);
        WSACleanup();
        return 1;
    }
    listen(listener, SOMAXCONN);

    PrintLine("[TurboGet] " + std::string(kVersion) + " - local API server (browser integration)");
    PrintLine("[TurboGet] Listening on http://127.0.0.1:" + std::to_string(opt_.port) +
              " (loopback only)");
    PrintLine("[TurboGet] Download dir: " + util::W2U8(dir_));
    PrintLine("[TurboGet] Ctrl+C to stop.");

    while (!ShutdownRequested()) {
        fd_set set;
        FD_ZERO(&set);
        FD_SET(listener, &set);
        timeval tv{};
        tv.tv_sec = 0;
        tv.tv_usec = 200 * 1000;
        int ready = select(0, &set, nullptr, nullptr, &tv);
        if (ready > 0 && FD_ISSET(listener, &set)) {
            SOCKET client = accept(listener, nullptr, nullptr);
            if (client != INVALID_SOCKET) {
                std::thread([this, client]() { HandleClient(client); }).detach();
            }
        }
    }
    closesocket(listener);
    WSACleanup();
    PrintLine("[TurboGet] Server stopped.");
    return 0;
}

void ApiServerImpl::HandleClient(SOCKET client) {
    DWORD timeout = 5000;
    setsockopt(client, SOL_SOCKET, SO_RCVTIMEO, (const char*)&timeout, sizeof(timeout));

    std::string raw;
    char buf[4096];
    const size_t kMaxHeader = 64 * 1024;
    while (raw.find("\r\n\r\n") == std::string::npos) {
        int n = recv(client, buf, sizeof(buf), 0);
        if (n <= 0) {
            closesocket(client);
            return;
        }
        raw.append(buf, (size_t)n);
        if (raw.size() > kMaxHeader) break;
    }

    size_t eol = raw.find("\r\n");
    std::string line = eol == std::string::npos ? raw : raw.substr(0, eol);
    std::istringstream iss(line);
    std::string method, target;
    iss >> method >> target;

    std::string path = target;
    std::string qs;
    size_t qpos = target.find('?');
    if (qpos != std::string::npos) {
        path = target.substr(0, qpos);
        qs = target.substr(qpos + 1);
    }
    Params q = ParseQuery(qs);

    if (!opt_.token.empty() && GetParam(q, "token") != opt_.token) {
        SendResponse(client, 401, "{\"ok\":false,\"error\":\"invalid API token\"}");
        closesocket(client);
        return;
    }

    int status = 200;
    std::string body = HandleRequest(method, path, q, status);
    SendResponse(client, status, body);
    closesocket(client);
}

std::shared_ptr<Task> ApiServerImpl::FindTask(int id) {
    std::lock_guard<std::mutex> lk(tasksMutex_);
    for (auto& t : tasks_)
        if (t->id == id) return t;
    return nullptr;
}

std::vector<ApiTaskSnapshot> ApiServerImpl::Snapshot() {
    std::vector<std::shared_ptr<Task>> copy;
    {
        std::lock_guard<std::mutex> lk(tasksMutex_);
        copy = tasks_;
    }
    std::vector<ApiTaskSnapshot> out;
    out.reserve(copy.size());
    for (auto& t : copy) {
        ApiTaskSnapshot s;
        s.id = t->id;
        s.url = t->url;
        s.state = StateName(t->state.load());
        s.done = t->done.load();
        s.total = t->total.load();
        {
            std::lock_guard<std::mutex> lk(t->mtx);
            s.seconds = t->seconds;
            s.message = t->message;
            s.output = t->output;
            s.sha256 = t->sha256;
        }
        out.push_back(std::move(s));
    }
    return out;
}

bool ApiServerImpl::Cancel(int id) { return CancelTask(id); }

bool ApiServerImpl::Remove(int id) {
    std::shared_ptr<Task> task;
    {
        std::lock_guard<std::mutex> lk(tasksMutex_);
        for (auto& t : tasks_)
            if (t->id == id) {
                task = t;
                break;
            }
    }
    if (!task) return false;

    task->cancelRequested.store(true);
    std::shared_ptr<Downloader> dl;
    {
        std::lock_guard<std::mutex> lk(task->mtx);
        dl = task->dl;
    }
    if (dl) dl->Cancel();

    std::lock_guard<std::mutex> lk(tasksMutex_);
    tasks_.erase(std::remove_if(tasks_.begin(), tasks_.end(),
                                [id](const std::shared_ptr<Task>& p) { return p->id == id; }),
                 tasks_.end());
    return true;
}

int ApiServerImpl::StartTask(const std::string& url, const Params& q) {
    int threads = opt_.threads;
    int chunkKiB = (int)(opt_.chunkSize / 1024);
    int retries = opt_.retries;
    bool force = Truthy(GetParam(q, "force"));
    if (!GetParam(q, "threads").empty())
        threads = std::max(1, std::min(32, atoi(GetParam(q, "threads").c_str())));
    if (!GetParam(q, "chunk").empty())
        chunkKiB = std::max(0, std::min(65536, atoi(GetParam(q, "chunk").c_str())));
    if (!GetParam(q, "retries").empty())
        retries = std::max(0, std::min(20, atoi(GetParam(q, "retries").c_str())));
    uint64_t limitBps = opt_.limitBytesPerSec;
    if (!GetParam(q, "limit").empty()) {
        int kib = atoi(GetParam(q, "limit").c_str());
        limitBps = kib > 0 ? (uint64_t)kib * 1024 : 0;
    }

    std::wstring requestedPath;
    std::string outputParam = GetParam(q, "output");
    if (!outputParam.empty()) {
        std::wstring w = util::SanitizeFileName(fs::path(util::U82W(outputParam)).filename().wstring());
        if (!w.empty()) requestedPath = (fs::path(dir_) / w).wstring();
    }

    std::string audioUrl;
    std::string audioParam = GetParam(q, "audio");
    if (!audioParam.empty() && IsHttpUrl(audioParam)) audioUrl = audioParam;

    HeaderList headers = HeadersFromQuery(q);

    std::vector<PostAction> posts = opt_.postActions;
    auto postHit = q.find("post");
    if (postHit != q.end()) {
        posts.clear();
        for (const auto& raw : postHit->second) {
            PostAction action;
            std::string perr;
            if (ParsePostAction(raw, action, perr))
                posts.push_back(action);
            else
                PrintLine("[api] ignoring invalid post action: " + raw + " (" + perr + ")");
        }
    }

    std::shared_ptr<Task> task;
    {
        std::lock_guard<std::mutex> lk(tasksMutex_);
        task = std::make_shared<Task>();
        task->id = nextId_++;
        task->url = url;
        task->audioUrl = audioUrl;
        task->requestedPath = requestedPath;
        task->threads = threads;
        task->chunkKiB = chunkKiB;
        task->retries = retries;
        task->force = force;
        task->limitBytesPerSec = limitBps;
        task->headers = headers;
        task->postActions = posts;
        tasks_.push_back(task);
    }
    if (!opt_.queueExternally) PumpQueue();
    return task->id;
}

bool ApiServerImpl::Start(int id) {
    auto task = FindTask(id);
    if (!task || task->state.load() != kStateQueued) return false;
    std::thread([this, task]() {
        RunTask(task, task->headers, task->threads, (uint64_t)task->chunkKiB * 1024,
                task->retries, task->force);
    }).detach();
    return true;
}

void ApiServerImpl::PumpQueue() {
    if (opt_.queueExternally) return;
    std::vector<std::shared_ptr<Task>> start;
    {
        std::lock_guard<std::mutex> lk(tasksMutex_);
        int running = 0;
        for (auto& t : tasks_)
            if (t->state.load() == kStateRunning) ++running;
        for (auto& t : tasks_) {
            if (opt_.maxConcurrent > 0 && running >= opt_.maxConcurrent) break;
            if (t->state.load() == kStateQueued) {
                start.push_back(t);
                ++running;
            }
        }
    }
    for (auto& t : start) Start(t->id);
}

void ApiServerImpl::RunTask(std::shared_ptr<Task> task, HeaderList headers, int threads,
                            uint64_t chunkSize, int retries, bool force) {
    if (!task->audioUrl.empty()) {
        RunPairTask(task, std::move(headers), threads, chunkSize, retries, force);
        return;
    }
    DownloadOptions o;
    o.url = util::U82W(task->url);
    o.urlUtf8 = task->url;
    o.outputPath = task->requestedPath;
    if (o.outputPath.empty() && !task->output.empty())
        o.outputPath = util::U82W(task->output);  // resume uses the already-resolved path
    o.outputDir = dir_;
    o.autoRename = true;
    o.threads = threads;
    o.chunkSize = chunkSize;
    o.retries = retries;
    o.force = force;
    o.quiet = true;
    o.limitBytesPerSec = task->limitBytesPerSec;
    o.extraHeaders = std::move(headers);
    std::weak_ptr<Task> weak = task;
    o.onProgress = [weak](uint64_t done, uint64_t total) {
        if (auto t = weak.lock()) {
            t->done.store(done);
            t->total.store(total);
        }
    };
    o.onOutput = [weak](const std::wstring& path) {
        if (auto t = weak.lock()) {
            std::lock_guard<std::mutex> lk(t->mtx);
            t->output = util::W2U8(path);
        }
    };

    auto dl = std::make_shared<Downloader>(http_, o);
    {
        std::lock_guard<std::mutex> lk(task->mtx);
        task->dl = dl;
    }
    if (task->cancelRequested.load()) dl->Cancel();
    task->state.store(kStateRunning);

    DownloadResult r = dl->Run();
    std::string doneMessage;
    if (r.ok) {
        doneMessage = r.note;
        if (!task->postActions.empty() && !r.outputPath.empty()) {
            PostOutcome po = RunPostActions(task->postActions, r.outputPath, task->force);
            std::string postText = JoinPostOutcome(po);
            if (!postText.empty())
                doneMessage = doneMessage.empty() ? postText : doneMessage + " | " + postText;
        }
        if (doneMessage.empty()) doneMessage = "ok";
    }
    {
        std::lock_guard<std::mutex> lk(task->mtx);
        task->dl.reset();
        if (r.ok) {
            task->state.store(kStateDone);
            task->message = doneMessage;
        } else if (r.cancelled) {
            task->state.store(kStateCancelled);
            task->message = r.error;
        } else {
            task->state.store(kStateError);
            task->message = r.error;
        }
        task->sha256 = r.sha256Hex;
        task->seconds = r.seconds;
        if (r.size > 0 && !r.cancelled) task->total.store(r.size);
        if (!r.outputPath.empty()) task->output = util::W2U8(r.outputPath);
    }

    char line[512];
    snprintf(line, sizeof(line), "[api] task %d %s: %s", task->id,
             StateName(task->state.load()).c_str(), task->url.c_str());
    PrintLine(line);
    PumpQueue();
}

// Downloads a video URL plus an optional audio URL, then remuxes both into one
// MP4 with ffmpeg (stream copy). Used by the extension for DASH sites such as
// Bilibili that serve video and audio as separate m4s tracks.
void ApiServerImpl::RunPairTask(std::shared_ptr<Task> task, HeaderList headers, int threads,
                                uint64_t chunkSize, int retries, bool force) {
    const auto t0 = std::chrono::steady_clock::now();
    auto elapsed = [&]() {
        return std::chrono::duration<double>(std::chrono::steady_clock::now() - t0).count();
    };
    auto setMessage = [&](const std::string& m) {
        std::lock_guard<std::mutex> lk(task->mtx);
        task->message = m;
    };

    task->state.store(kStateRunning);
    const std::wstring finalPath =
        ReservePairOutput(dir_, task->requestedPath, task->url, force, task->id);
    const std::wstring vtmp = finalPath + L".video.part";
    const std::wstring atmp = finalPath + L".audio.part";
    auto removeTemps = [&]() {
        std::error_code ec;
        fs::remove(vtmp, ec);
        fs::remove(vtmp + L".tgstate", ec);
        fs::remove(atmp, ec);
        fs::remove(atmp + L".tgstate", ec);
    };
    auto finish = [&](int state, const std::string& message, const std::wstring& output,
                      uint64_t size, const std::string& sha) {
        std::string finalMessage = message;
        if (state == kStateDone && !output.empty() && !task->postActions.empty()) {
            PostOutcome po = RunPostActions(task->postActions, output, force);
            std::string postText = JoinPostOutcome(po);
            if (!postText.empty())
                finalMessage = (finalMessage.empty() || finalMessage == "ok")
                                   ? postText
                                   : finalMessage + " | " + postText;
        }
        {
            std::lock_guard<std::mutex> lk(task->mtx);
            task->state.store(state);
            task->message = finalMessage;
            task->seconds = elapsed();
            if (!output.empty()) task->output = util::W2U8(output);
            if (!sha.empty()) task->sha256 = sha;
            if (state == kStateDone && size > 0) {
                task->done.store(size);
                task->total.store(size);
            }
        }
        char line[512];
        snprintf(line, sizeof(line), "[api] task %d %s: %s", task->id, StateName(state).c_str(),
                 task->url.c_str());
        PrintLine(line);
        PumpQueue();
    };

    removeTemps();
    {
        std::lock_guard<std::mutex> lk(task->mtx);
        task->output = util::W2U8(finalPath);
    }

    uint64_t vSize = 0, aSize = 0;
    ProbeResult pv = http_.Probe(util::U82W(task->url), headers);
    if (pv.ok && pv.hasSize) vSize = pv.size;
    ProbeResult pa = http_.Probe(util::U82W(task->audioUrl), headers);
    if (pa.ok && pa.hasSize) aSize = pa.size;
    if (vSize && aSize) task->total.store(vSize + aSize);

    // A "video" that is a few bytes / text is almost always an analytics or
    // error endpoint caught by mistake (Bilibili's data.bilibili.com answers
    // 2-byte "ok"), or an expired link. Fail loudly instead of saving junk.
    const std::string vct = util::ToLower(util::W2U8(pv.contentType));
    const bool badType = vct.find("text/") != std::string::npos ||
                         vct.find("json") != std::string::npos ||
                         vct.find("html") != std::string::npos;
    if ((pv.hasSize && pv.size < 4096) || badType) {
        ReleasePairOutput(finalPath);
        removeTemps();
        std::string msg = "视频地址异常：返回 ";
        if (pv.hasSize) msg += std::to_string(pv.size) + " 字节";
        else msg += "非视频内容";
        if (!vct.empty()) msg += "（" + vct + "）";
        msg += "，可能抓到了统计/日志地址或链接已过期；请在页面重新播放后再试";
        finish(kStateError, msg, L"", 0, "");
        return;
    }

    if (task->cancelRequested.load()) {
        ReleasePairOutput(finalPath);
        removeTemps();
        finish(kStateCancelled, "已取消", L"", 0, "");
        return;
    }

    auto runOne = [&](const std::string& url, const std::wstring& out, uint64_t baseDone,
                      uint64_t knownTotal, uint64_t& gotSize, std::string& err) -> bool {
        DownloadOptions o;
        o.url = util::U82W(url);
        o.urlUtf8 = url;
        o.outputPath = out;
        o.outputDir = dir_;
        o.autoRename = false;
        o.threads = threads;
        o.chunkSize = chunkSize;
        o.retries = retries;
        o.force = true;  // temp file, always start fresh
        o.quiet = true;
        o.limitBytesPerSec = task->limitBytesPerSec;
        o.extraHeaders = headers;
        const uint64_t knownAll = (vSize && aSize) ? vSize + aSize : 0;
        std::weak_ptr<Task> weak = task;
        o.onProgress = [weak, baseDone, knownTotal, knownAll](uint64_t done, uint64_t total) {
            if (auto t = weak.lock()) {
                t->done.store(baseDone + done);
                uint64_t all = knownAll;
                if (!all && knownTotal) all = baseDone + knownTotal;
                if (!all && total) all = baseDone + total;
                if (all) t->total.store(all);
            }
        };
        auto dl = std::make_shared<Downloader>(http_, o);
        {
            std::lock_guard<std::mutex> lk(task->mtx);
            task->dl = dl;
        }
        if (task->cancelRequested.load()) dl->Cancel();
        DownloadResult r = dl->Run();
        {
            std::lock_guard<std::mutex> lk(task->mtx);
            task->dl.reset();
        }
        gotSize = r.size;
        if (!r.ok) {
            err = r.cancelled ? "cancelled" : r.error;
            return false;
        }
        return true;
    };

    std::string fail;
    bool cancelled = false;
    uint64_t videoBytes = vSize;
    bool ok = false;

    setMessage("正在下载视频…");
    ok = runOne(task->url, vtmp, 0, vSize, videoBytes, fail);
    if (!ok) {
        cancelled = (fail == "cancelled") || task->cancelRequested.load();
    } else if (task->cancelRequested.load()) {
        cancelled = true;
        ok = false;
    } else {
        std::error_code vec;
        const uint64_t vsz = fs::file_size(vtmp, vec);
        if (vec || vsz < 4096) {
            ok = false;
            fail = "视频数据异常：只下载到 " + std::to_string(vsz) + " 字节，请刷新页面后重试";
        } else {
            setMessage("正在下载音频…");
            uint64_t audioBytes = aSize;
            ok = runOne(task->audioUrl, atmp, videoBytes, aSize, audioBytes, fail);
            if (!ok) cancelled = (fail == "cancelled") || task->cancelRequested.load();
        }
    }

    if (!ok) {
        ReleasePairOutput(finalPath);
        removeTemps();
        if (cancelled)
            finish(kStateCancelled, "已取消", L"", 0, "");
        else
            finish(kStateError, fail.empty() ? "download failed" : fail, L"", 0, "");
        return;
    }

    setMessage("正在合并音视频…");
    std::wstring muxErr;
    bool merged = MuxAv(vtmp, atmp, finalPath, muxErr, &task->cancelRequested);
    if (merged) {
        removeTemps();
        std::error_code ec;
        uint64_t size = fs::file_size(finalPath, ec);
        std::string hashErr;
        std::string sha = Sha256OfFile(finalPath, hashErr);
        ReleasePairOutput(finalPath);
        finish(kStateDone, "ok", finalPath, size, sha);
        return;
    }

    if (task->cancelRequested.load() || muxErr == L"cancelled") {
        ReleasePairOutput(finalPath);
        removeTemps();
        finish(kStateCancelled, "已取消", L"", 0, "");
        return;
    }

    // No usable muxer: keep the video track and leave the audio beside it.
    std::error_code ec;
    fs::remove(finalPath, ec);
    fs::rename(vtmp, finalPath, ec);
    if (ec || !fs::exists(finalPath)) {
        ReleasePairOutput(finalPath);
        removeTemps();
        finish(kStateError, "cannot save the video track", L"", 0, "");
        return;
    }
    fs::path audioKeepPath = fs::path(finalPath);
    audioKeepPath.replace_extension(L".audio.m4s");
    const std::wstring audioKeep = audioKeepPath.wstring();
    std::error_code aec;
    fs::remove(audioKeep, aec);
    fs::rename(atmp, audioKeep, aec);
    bool audioKept = !aec && fs::exists(audioKeep);
    if (!audioKept) fs::remove(atmp, aec);
    fs::remove(vtmp + L".tgstate", ec);
    fs::remove(atmp + L".tgstate", aec);

    uint64_t size = fs::file_size(finalPath, ec);
    std::string hashErr;
    std::string sha = Sha256OfFile(finalPath, hashErr);
    std::string msg;
    std::wstring reason = muxErr;
    if (reason.find(L"ffmpeg not found") != std::wstring::npos)
        msg = "已保存视频，但未找到 ffmpeg，音频未合并";
    else
        msg = "已保存视频，但合并失败（" + util::W2U8(reason) + "）";
    if (audioKept) msg += "；音频已单独保存为 " + util::W2U8(audioKeepPath.filename().wstring());
    if (msg.size() > 220) msg.resize(220);
    ReleasePairOutput(finalPath);
    finish(kStateDone, msg, finalPath, size, sha);
}

bool ApiServerImpl::CancelTask(int id) {
    auto task = FindTask(id);
    if (!task) return false;
    task->cancelRequested.store(true);
    std::shared_ptr<Downloader> dl;
    {
        std::lock_guard<std::mutex> lk(task->mtx);
        dl = task->dl;
    }
    if (dl) dl->Cancel();
    return true;
}

bool ApiServerImpl::Resume(int id) { return ResumeTask(id); }

bool ApiServerImpl::ResumeTask(int id) {
    auto task = FindTask(id);
    if (!task) return false;
    int st = task->state.load();
    if (st == kStateRunning || st == kStateDone || st == kStateQueued) return false;
    // A cancelled single-stream transfer leaves a partial without .tgstate;
    // restart it instead of failing with "output file already exists".
    {
        std::lock_guard<std::mutex> lk(task->mtx);
        std::wstring out = task->requestedPath.empty() ? util::U82W(task->output)
                                                       : task->requestedPath;
        if (!out.empty()) {
            std::error_code ec;
            if (fs::exists(out, ec) && !fs::exists(out + L".tgstate", ec)) task->force = true;
        }
    }
    task->cancelRequested.store(false);
    task->state.store(kStateQueued);
    PumpQueue();
    return true;
}

std::string ApiServerImpl::HandleRequest(const std::string& method, const std::string& path,
                                         const Params& q, int& status) {
    status = 200;
    if (method == "OPTIONS") {
        status = 204;
        return "";
    }
    if (method != "GET") {
        status = 400;
        return "{\"ok\":false,\"error\":\"only GET is supported\"}";
    }
    if (path == "/api/ping") {
        size_t count;
        {
            std::lock_guard<std::mutex> lk(tasksMutex_);
            count = tasks_.size();
        }
        return "{\"ok\":true,\"name\":\"TurboGet\",\"version\":\"" + std::string(kVersion) +
               "\",\"tasks\":" + std::to_string(count) + "}";
    }
    if (path == "/api/download") {
        std::string url = GetParam(q, "url");
        if (!IsHttpUrl(url)) {
            status = 400;
            return "{\"ok\":false,\"error\":\"missing or invalid url\"}";
        }
        int id = StartTask(url, q);
        if (id <= 0) {
            status = 400;
            return "{\"ok\":false,\"error\":\"cannot start task\"}";
        }
        return "{\"ok\":true,\"id\":" + std::to_string(id) + "}";
    }
    if (path == "/api/probe") {
        // Lightweight reachability check used by the extension before it
        // cancels a browser download: same URL/headers/cookies, no task.
        std::string url = GetParam(q, "url");
        if (!IsHttpUrl(url)) {
            status = 400;
            return "{\"ok\":false,\"error\":\"missing or invalid url\"}";
        }
        ProbeResult pr = http_.Probe(util::U82W(url), HeadersFromQuery(q));
        std::string body = "{\"ok\":";
        body += pr.ok ? "true" : "false";
        body += ",\"status\":" + std::to_string(pr.statusCode);
        if (pr.ok) {
            body += ",\"size\":" + std::to_string(pr.hasSize ? pr.size : 0);
            body += ",\"range\":";
            body += pr.rangeSupported ? "true" : "false";
        } else {
            body += ",\"error\":\"" + JsonEscape(pr.error) + "\"";
        }
        body += "}";
        return body;
    }
    if (path == "/api/tasks") {
        std::vector<std::shared_ptr<Task>> copy;
        {
            std::lock_guard<std::mutex> lk(tasksMutex_);
            copy = tasks_;
        }
        std::string out = "{\"ok\":true,\"tasks\":[";
        for (size_t i = 0; i < copy.size(); ++i) {
            if (i) out += ",";
            out += TaskJson(copy[i]);
        }
        out += "]}";
        return out;
    }
    const std::string prefix = "/api/tasks/";
    if (path.rfind(prefix, 0) == 0) {
        std::string rest = path.substr(prefix.size());
        bool cancel = false;
        size_t slash = rest.find('/');
        std::string idPart = rest;
        if (slash != std::string::npos) {
            idPart = rest.substr(0, slash);
            cancel = rest.substr(slash) == "/cancel";
        }
        int id = atoi(idPart.c_str());
        if (id <= 0) {
            status = 400;
            return "{\"ok\":false,\"error\":\"invalid task id\"}";
        }
        if (cancel) {
            if (!CancelTask(id)) {
                status = 404;
                return "{\"ok\":false,\"error\":\"task not found\"}";
            }
            return "{\"ok\":true}";
        }
        auto task = FindTask(id);
        if (!task) {
            status = 404;
            return "{\"ok\":false,\"error\":\"task not found\"}";
        }
        return "{\"ok\":true,\"task\":" + TaskJson(task) + "}";
    }
    status = 404;
    return "{\"ok\":false,\"error\":\"not found\"}";
}

}  // namespace

std::shared_ptr<ApiServerHandle> StartApiServer(HttpClient& http, const ServeOptions& opt) {
    auto server = std::make_shared<ApiServerImpl>(http, opt);
    std::thread([server]() { server->Run(); }).detach();
    return server;
}

int RunApiServer(HttpClient& http, const ServeOptions& opt) {
    ApiServerImpl server(http, opt);
    return server.Run();
}

}  // namespace tg
