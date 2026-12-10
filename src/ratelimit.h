#pragma once
#include <atomic>
#include <chrono>
#include <cstdint>
#include <mutex>
#include <thread>

namespace tg {

// Aggregate speed cap shared by all download workers of one task.
//
// Consume(n) reserves n bytes of "transmission time" on a single virtual
// wire and sleeps until that slot ends. Aggregate throughput therefore stays
// at bytesPerSec no matter how many workers call it concurrently: the total
// scheduled time for N bytes is exactly N / bytesPerSec. Sleeping happens
// outside the lock, and the cancel flag aborts the wait promptly.
class RateLimiter {
public:
    explicit RateLimiter(uint64_t bytesPerSec) : rate_((double)bytesPerSec) {}

    bool active() const { return rate_ > 0.0; }

    void Consume(uint64_t n, const std::atomic<bool>& cancel) {
        if (rate_ <= 0.0 || n == 0) return;
        std::chrono::steady_clock::time_point until;
        {
            std::lock_guard<std::mutex> lk(m_);
            auto now = std::chrono::steady_clock::now();
            if (next_ < now) next_ = now;
            next_ += std::chrono::duration_cast<std::chrono::steady_clock::duration>(
                std::chrono::duration<double>((double)n / rate_));
            until = next_;
        }
        while (std::chrono::steady_clock::now() < until) {
            if (cancel.load()) return;
            std::this_thread::sleep_for(std::chrono::milliseconds(15));
        }
    }

private:
    double rate_;
    std::mutex m_;
    std::chrono::steady_clock::time_point next_{};
};

}  // namespace tg
