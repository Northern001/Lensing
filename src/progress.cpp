#include "progress.h"

#include <windows.h>

#include <cmath>
#include <cstdio>
#include <iostream>

#include "util.h"

namespace tg {

namespace {
bool StderrIsTty() {
    HANDLE h = GetStdHandle(STD_ERROR_HANDLE);
    DWORD mode = 0;
    return GetConsoleMode(h, &mode) != 0;
}
}  // namespace

Progress::Progress(bool quiet) : quiet_(quiet), tty_(StderrIsTty()) {}

void Progress::SetTotal(uint64_t total) { total_ = total; }

void Progress::Tick(uint64_t doneBytes) {
    if (quiet_) return;

    auto now = std::chrono::steady_clock::now();
    if (!started_) {
        started_ = true;
        lastBytes_ = doneBytes;
        lastTime_ = now;
        lastPrint_ = now;
        return;
    }
    double dt = std::chrono::duration<double>(now - lastTime_).count();
    if (dt > 0.001) {
        double inst = (double)(doneBytes - lastBytes_) / dt;
        speed_ = (speed_ <= 0.0) ? inst : 0.55 * speed_ + 0.45 * inst;
        lastBytes_ = doneBytes;
        lastTime_ = now;
    }
    if (!tty_ && std::chrono::duration<double>(now - lastPrint_).count() < 2.0) return;
    lastPrint_ = now;
    Render(doneBytes, false);
}

void Progress::Finish(uint64_t doneBytes) {
    if (quiet_) return;
    auto now = std::chrono::steady_clock::now();
    if (started_) {
        double dt = std::chrono::duration<double>(now - lastTime_).count();
        if (dt > 0.05) {
            double inst = (double)(doneBytes - lastBytes_) / dt;
            speed_ = (speed_ <= 0.0) ? inst : 0.6 * speed_ + 0.4 * inst;
        }
    }
    Render(doneBytes, true);
    std::cerr << "\n";
    std::cerr.flush();
}

void Progress::Render(uint64_t doneBytes, bool final) {
    char buf[512];
    double pct = total_ ? (100.0 * (double)doneBytes / (double)total_) : 0.0;
    if (pct > 100.0) pct = 100.0;
    if (final && total_ && doneBytes >= total_) pct = 100.0;

    if (tty_) {
        const int width = 24;
        int fill = (int)(pct / 100.0 * width);
        if (fill > width) fill = width;
        std::string bar((size_t)width, '-');
        for (int i = 0; i < fill; ++i) bar[(size_t)i] = '#';
        if (fill < width && fill > 0) bar[(size_t)fill] = '>';
        if (total_) {
            double eta = speed_ > 1.0 ? ((double)total_ - (double)doneBytes) / speed_ : -1.0;
            if (doneBytes >= total_) eta = 0.0;
            snprintf(buf, sizeof(buf), "[%s] %5.1f%%  %s/%s  %s  ETA %s", bar.c_str(), pct,
                     util::FormatBytes(doneBytes).c_str(), util::FormatBytes(total_).c_str(),
                     util::FormatSpeed(speed_).c_str(), util::FormatEta(eta).c_str());
        } else {
            snprintf(buf, sizeof(buf), "[%s]  %s  %s", bar.c_str(),
                     util::FormatBytes(doneBytes).c_str(), util::FormatSpeed(speed_).c_str());
        }
        std::string line(buf);
        if (line.size() < 78) line.append(78 - line.size(), ' ');
        std::cerr << "\r" << line;
    } else {
        if (total_)
            snprintf(buf, sizeof(buf), "Progress: %5.1f%%  %llu / %llu bytes  %s  ETA %s", pct,
                     (unsigned long long)doneBytes, (unsigned long long)total_,
                     util::FormatSpeed(speed_).c_str(),
                     util::FormatEta(speed_ > 1.0 ? ((double)total_ - (double)doneBytes) / speed_ : -1.0).c_str());
        else
            snprintf(buf, sizeof(buf), "Progress: %llu bytes  %s",
                     (unsigned long long)doneBytes, util::FormatSpeed(speed_).c_str());
        std::cerr << buf << "\n";
    }
    std::cerr.flush();
}

}  // namespace tg
