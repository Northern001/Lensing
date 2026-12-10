#pragma once

#include <cstdint>
#include <functional>
#include <string>

#include "http_client.h"

namespace tg {

struct UpdateInfo {
    bool ok = false;             // the update check itself succeeded
    bool available = false;      // a newer release with a win64 zip exists
    std::string latestVersion;   // normalized, e.g. "0.8.0-demo"
    std::string tag;             // "v0.8.0-demo"
    std::string releaseUrl;      // GitHub release page
    std::string zipUrl;          // browser_download_url
    std::string zipApiUrl;       // assets API URL (fallback)
    std::string sumsUrl;         // SHA256SUMS.txt browser URL
    std::string sumsApiUrl;      // SHA256SUMS.txt API URL
    std::string error;
};

// Compares "0.8.0-demo" style versions by numeric components; stable beats demo
// when the numbers are equal.
bool IsNewerVersion(const std::string& latest, const std::string& current);
std::string NormalizeVersion(const std::string& raw);

// Queries the GitHub releases API (override with TURBOGET_UPDATE_API, used by
// tests) and picks the newest release that ships a TurboGet-*-win64.zip asset.
UpdateInfo CheckForUpdate(HttpClient& http, const std::string& currentVersion);

// Downloads the win64 zip to destZip, verifies it against SHA256SUMS.txt and
// extracts it. Returns false with a human-readable error on failure.
bool DownloadUpdatePackage(HttpClient& http, const UpdateInfo& info,
                           const std::wstring& destZip, std::string& err,
                           const std::function<void(int percent)>& progress = {});

// Extracts the zip, verifies its layout, then writes and starts a hidden
// PowerShell updater that waits for this process to exit, replaces the files in
// the executable directory (including browser-extension/), and optionally
// restarts the GUI. The caller must exit promptly after this returns true.
bool ApplyUpdate(const std::wstring& zipPath, const UpdateInfo& info, bool restartGui,
                 std::string& err);

}  // namespace tg
