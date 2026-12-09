#pragma once
#include <string>

namespace tg {
namespace filename {

// Parse an RFC 6266 Content-Disposition header and return the suggested file
// name (filename* is preferred over filename). Handles quoted strings, UTF-8
// percent-encoding and the common case of raw UTF-8 header bytes that WinHTTP
// surfaces as Latin-1. Returns an empty string when no usable name is present.
std::wstring FromContentDisposition(const std::wstring& header);

// Map a Content-Type value to a file extension including the dot (".pdf"),
// or an empty string when the type is unknown.
std::wstring ExtensionForContentType(const std::wstring& contentType);

// Pick a local file name using this priority:
//   1. Content-Disposition
//   2. last path segment of the final URL (after redirects)
//   3. last path segment of the original URL
//   4. "download" + extension guessed from Content-Type
std::wstring Choose(const std::wstring& originalUrl, const std::wstring& finalUrl,
                    const std::wstring& contentDisposition, const std::wstring& contentType);

}  // namespace filename
}  // namespace tg
