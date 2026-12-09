#pragma once
#include <cstdint>
#include <string>

#include "http_client.h"

namespace tg {

struct ServeOptions {
    int port = 8765;
    std::wstring downloadDir;  // empty -> %USERPROFILE%\Downloads (fallback: cwd)
    int threads = 8;           // defaults for tasks that do not override
    uint64_t chunkSize = 0;  // 0 = auto per task
    int retries = 5;
};

// Runs the local control API until Ctrl+C. Loopback only.
// Endpoints:
//   GET /api/ping
//   GET /api/download?url=...&threads=&chunk=&retries=&force=&output=&header=K:V
//   GET /api/tasks
//   GET /api/tasks/<id>
//   GET /api/tasks/<id>/cancel
int RunApiServer(HttpClient& http, const ServeOptions& opt);

}  // namespace tg
