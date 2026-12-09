#pragma once
#include <atomic>
#include <string>

#include "downloader.h"

namespace tg {

// True when the URL path looks like an HLS playlist (.m3u8 / .m3u).
bool LooksLikeHlsUrl(const std::wstring& url);

// Downloads a VOD HLS stream (master or media playlist) to a single .ts/.mp4
// file. Supports relative URLs, AES-128 keys, EXT-X-MAP and byte ranges.
// Live playlists and SAMPLE-AES/DRM are rejected.
DownloadResult DownloadHls(HttpClient& http, const DownloadOptions& opt,
                           std::atomic<bool>& cancel);

}  // namespace tg
