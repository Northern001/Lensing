#pragma once
#include <atomic>
#include <string>

#include "downloader.h"

namespace tg {

// True when the URL path looks like a DASH manifest (.mpd).
bool LooksLikeDashUrl(const std::wstring& url);

// Downloads a static (VOD) DASH stream described by an MPD manifest: picks the
// highest-bandwidth video and audio representations, fetches their segment
// templates (SegmentTimeline or duration) / SegmentLists through the shared
// segmented engine (concurrency + resume), then remuxes both with ffmpeg when
// available. Without ffmpeg the video is kept and the audio is saved next to
// it as "<name>.audio.m4a".
DownloadResult DownloadDash(HttpClient& http, const DownloadOptions& opt,
                            std::atomic<bool>& cancel);

}  // namespace tg
