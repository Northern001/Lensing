#pragma once
#include <chrono>
#include <cstdint>
#include <string>

namespace tg {

// Live console progress: single updating line on a TTY, periodic lines when
// stderr is redirected. All output goes to stderr so stdout stays clean for
// machine-readable summaries.
class Progress {
public:
    explicit Progress(bool quiet);

    void SetTotal(uint64_t total);  // 0 = unknown
    void Tick(uint64_t doneBytes);
    void Finish(uint64_t doneBytes);

private:
    void Render(uint64_t doneBytes, bool final);

    bool quiet_;
    bool tty_;
    uint64_t total_ = 0;
    uint64_t lastBytes_ = 0;
    double speed_ = 0.0;
    bool started_ = false;
    std::chrono::steady_clock::time_point lastTime_;
    std::chrono::steady_clock::time_point lastPrint_;
};

}  // namespace tg
