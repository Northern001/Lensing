#pragma once
#include <cstdint>
#include <memory>
#include <string>
#include <vector>

#include "http_client.h"
#include "postprocess.h"

namespace tg {

struct ServeOptions {
    int port = 8765;
    std::wstring downloadDir;  // empty -> %USERPROFILE%\Downloads (fallback: cwd)
    int threads = 8;           // defaults for tasks that do not override
    uint64_t chunkSize = 0;  // 0 = auto per task
    int retries = 5;
    int maxConcurrent = 0;       // 0 = unlimited
    bool queueExternally = false;  // GUI drives Start() through ApiServerHandle
    // When token is non-empty, every request must carry token=<value> in the
    // query string (extension popup has a matching field). Empty = no auth.
    std::string token;
    // Default aggregate speed cap for API tasks, bytes/sec; 0 = unlimited.
    uint64_t limitBytesPerSec = 0;
    // Proxy forwarded to protocols WinHTTP cannot proxy itself (FTP/FTPS).
    std::wstring proxy;
    // Applied after every successful API task unless the task sends post=.
    std::vector<PostAction> postActions;
};

// Read-only snapshot of a task created through the local API. Used by the GUI
// to show extension downloads in the same list as its own tasks.
struct ApiTaskSnapshot {
    int id = 0;
    std::string url;
    std::string state;  // queued | running | done | error | cancelled
    uint64_t done = 0;
    uint64_t total = 0;
    double seconds = 0.0;
    std::string message;
    std::string output;  // resolved path (UTF-8), empty while running
    std::string sha256;
};

// Handle to a running API server; safe to call from the UI thread.
class ApiServerHandle {
public:
    virtual ~ApiServerHandle() = default;
    virtual std::vector<ApiTaskSnapshot> Snapshot() = 0;
    virtual bool Cancel(int id) = 0;
    // Resumes a cancelled/error task with its original options and output path.
    virtual bool Resume(int id) = 0;
    // Starts a queued task (used by the GUI's unified queue).
    virtual bool Start(int id) = 0;
    // Cancels (if needed) and removes the task from the API table.
    virtual bool Remove(int id) = 0;
};

// Starts the server on a background thread and returns a handle immediately.
// The handle may outlive the server (e.g. when the port is already taken).
std::shared_ptr<ApiServerHandle> StartApiServer(HttpClient& http, const ServeOptions& opt);

// Runs the local control API until Ctrl+C. Loopback only.
// Endpoints:
//   GET /api/ping
//   GET /api/download?url=...&threads=&chunk=&retries=&force=&output=&header=K:V
//   GET /api/tasks
//   GET /api/tasks/<id>
//   GET /api/tasks/<id>/cancel
int RunApiServer(HttpClient& http, const ServeOptions& opt);

}  // namespace tg
