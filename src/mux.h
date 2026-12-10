#pragma once

#include <atomic>
#include <string>

namespace tg {

// Locates ffmpeg.exe (TURBOGET_FFMPEG, PATH, or common install dirs).
// Returns an empty string when not found.
std::wstring FindFfmpeg();

// Remuxes separate video/audio streams into one MP4 without re-encoding
// (ffmpeg -c copy). Returns false and fills `err` on failure; cancellation is
// reported as err == "cancelled". Overwrites `out` when it already exists.
bool MuxAv(const std::wstring& video, const std::wstring& audio, const std::wstring& out,
           std::wstring& err, std::atomic<bool>* cancel);

}  // namespace tg
