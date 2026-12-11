#pragma once
#include <cstdint>
#include <string>
#include <vector>

namespace util {

// UTF-8 <-> UTF-16 conversions (Windows wide APIs).
std::string W2U8(const std::wstring& w);
std::wstring U82W(const std::string& s);

// Human readable formatting.
std::string FormatBytes(uint64_t n);          // "12.34 MB"
std::string FormatSpeed(double bytesPerSec);  // "5.21 MB/s"
std::string FormatEta(double seconds);        // "00:03" / "1:02:03"
std::string FormatDuration(double seconds);   // "3.42 s"

std::string ToLower(std::string s);
bool ParseU64(const std::string& s, uint64_t& out);

// Write a file through "<path>.tmp.<pid>": flush to disk, then replace the
// destination atomically. Returns false (leaving the old file intact) on any
// failure. Used for config, task list and resume-state headers.
bool WriteFileAtomic(const std::wstring& path, const std::string& data);

// Percent-decoding for URL path segments (%20 etc). '+' is kept as-is.
std::string UrlDecode(const std::string& s);

// Replace characters that are illegal in Windows file names, trim trailing
// spaces/dots, cap length. Returns empty string if nothing usable is left.
std::wstring SanitizeFileName(const std::wstring& name);

// Resolve a (possibly relative) reference against an absolute http(s) base.
// Handles absolute URLs, "//host/path", absolute paths, query-only refs and
// "."/".." normalization.
std::string ResolveUrl(const std::string& base, const std::string& ref);

// Derive a safe local file name from the last path segment of a URL.
// Returns an empty string when the URL has no usable last segment.
std::wstring UrlLastSegment(const std::wstring& url);

// UrlLastSegment with "download.bin" as the fallback.
std::wstring FileNameFromUrl(const std::wstring& url);

// Expand a wildcard URL such as "https://x/img_[001-200].png" into the
// numbered list (zero padding follows the width of the first number).
// Returns an empty vector when the string has no valid pattern.
std::vector<std::wstring> ExpandUrlPattern(const std::wstring& url);

}  // namespace util
