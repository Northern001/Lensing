#include "filename.h"

#include <windows.h>

#include <cstdint>
#include <string>
#include <vector>

#include "util.h"

namespace tg {
namespace filename {
namespace {

std::wstring TrimW(std::wstring s) {
    size_t a = s.find_first_not_of(L" \t\r\n");
    size_t b = s.find_last_not_of(L" \t\r\n");
    if (a == std::wstring::npos) return L"";
    return s.substr(a, b - a + 1);
}

std::wstring LowerW(const std::wstring& s) {
    std::wstring out = s;
    for (wchar_t& c : out)
        if (c >= L'A' && c <= L'Z') c = (wchar_t)(c - L'A' + L'a');
    return out;
}

std::wstring BytesToWide(const std::string& bytes, UINT cp, bool strict) {
    if (bytes.empty()) return L"";
    DWORD flags = strict ? MB_ERR_INVALID_CHARS : 0;
    int n = MultiByteToWideChar(cp, flags, bytes.data(), (int)bytes.size(), nullptr, 0);
    if (n <= 0) return L"";
    std::wstring w((size_t)n, L'\0');
    MultiByteToWideChar(cp, flags, bytes.data(), (int)bytes.size(), w.data(), n);
    return w;
}

// Try UTF-8 first, then Latin-1.
std::wstring DecodeBytes(const std::string& bytes) {
    std::wstring u = BytesToWide(bytes, CP_UTF8, true);
    if (!u.empty()) return u;
    std::wstring l;
    l.reserve(bytes.size());
    for (unsigned char c : bytes) l.push_back((wchar_t)c);
    return l;
}

// WinHTTP may decode raw UTF-8 header bytes using the system ANSI codepage
// (GBK on Chinese Windows). Encode back through CP_ACP and try UTF-8 again.
std::wstring FixAnsiMojibake(const std::wstring& raw) {
    if (raw.empty()) return L"";
    int n = WideCharToMultiByte(CP_ACP, 0, raw.data(), (int)raw.size(), nullptr, 0, nullptr, nullptr);
    if (n <= 0) return L"";
    std::string bytes((size_t)n, '\0');
    WideCharToMultiByte(CP_ACP, 0, raw.data(), (int)raw.size(), bytes.data(), n, nullptr, nullptr);
    return BytesToWide(bytes, CP_UTF8, true);
}

std::vector<std::wstring> SplitParams(const std::wstring& header) {
    std::vector<std::wstring> parts;
    std::wstring cur;
    bool inQuote = false;
    bool esc = false;
    for (wchar_t c : header) {
        if (esc) {
            cur.push_back(c);
            esc = false;
            continue;
        }
        if (c == L'\\' && inQuote) {
            cur.push_back(c);
            esc = true;
            continue;
        }
        if (c == L'"') {
            inQuote = !inQuote;
            cur.push_back(c);
            continue;
        }
        if (c == L';' && !inQuote) {
            parts.push_back(cur);
            cur.clear();
            continue;
        }
        cur.push_back(c);
    }
    parts.push_back(cur);
    return parts;
}

std::wstring Unquote(const std::wstring& value) {
    std::wstring v = TrimW(value);
    bool quoted = v.size() >= 2 && v.front() == L'"' && v.back() == L'"';
    if (quoted) v = v.substr(1, v.size() - 2);
    std::wstring out;
    out.reserve(v.size());
    for (size_t i = 0; i < v.size(); ++i) {
        if (v[i] == L'\\' && i + 1 < v.size()) {
            out.push_back(v[++i]);
        } else {
            out.push_back(v[i]);
        }
    }
    return out;
}

// Header bytes arrive as Latin-1 code points; percent-decode and re-decode as
// UTF-8 when possible. Already-Unicode values are returned untouched (apart
// from optional percent decoding).
std::wstring DecodeHeaderName(const std::wstring& raw) {
    bool bytey = true;
    for (wchar_t c : raw) {
        if (c > 0xFF) {
            bytey = false;
            break;
        }
    }
    if (!bytey) {
        std::wstring fixed = FixAnsiMojibake(raw);
        if (!fixed.empty() && fixed != raw) return fixed;
        if (raw.find(L'%') != std::wstring::npos) {
            std::string decoded = util::UrlDecode(util::W2U8(raw));
            return util::U82W(decoded);
        }
        return raw;
    }
    std::string bytes;
    bytes.reserve(raw.size());
    for (wchar_t c : raw) bytes.push_back((char)(uint8_t)c);
    std::string decoded = util::UrlDecode(bytes);
    return DecodeBytes(decoded);
}

std::wstring ParseExtendedValue(const std::wstring& value) {
    // charset'language'percent-encoded-value
    size_t q1 = value.find(L'\'');
    if (q1 == std::wstring::npos) return L"";
    size_t q2 = value.find(L'\'', q1 + 1);
    if (q2 == std::wstring::npos) return L"";
    std::wstring charset = LowerW(value.substr(0, q1));
    std::string bytes = util::UrlDecode(util::W2U8(value.substr(q2 + 1)));
    if (charset == L"utf-8" || charset == L"utf8") return BytesToWide(bytes, CP_UTF8, false);
    if (charset == L"iso-8859-1" || charset == L"latin1") return DecodeBytes(bytes);
    return DecodeBytes(bytes);
}

}  // namespace

std::wstring FromContentDisposition(const std::wstring& header) {
    std::vector<std::wstring> parts = SplitParams(header);
    std::wstring plain;
    std::wstring extended;
    for (size_t i = 1; i < parts.size(); ++i) {
        std::wstring part = TrimW(parts[i]);
        size_t eq = part.find(L'=');
        if (eq == std::wstring::npos) continue;
        std::wstring key = LowerW(TrimW(part.substr(0, eq)));
        std::wstring value = Unquote(part.substr(eq + 1));
        if (key == L"filename*") {
            extended = ParseExtendedValue(value);
        } else if (key == L"filename") {
            plain = DecodeHeaderName(value);
        }
    }
    if (!extended.empty()) return extended;
    return plain;
}

std::wstring ExtensionForContentType(const std::wstring& contentType) {
    std::wstring ct = LowerW(contentType);
    size_t semi = ct.find(L';');
    if (semi != std::wstring::npos) ct = ct.substr(0, semi);
    ct = TrimW(ct);
    if (ct.empty()) return L"";

    struct Mapping {
        const wchar_t* type;
        const wchar_t* ext;
    };
    static const Mapping kMap[] = {
        {L"text/plain", L".txt"},
        {L"text/html", L".html"},
        {L"text/css", L".css"},
        {L"text/csv", L".csv"},
        {L"text/markdown", L".md"},
        {L"application/json", L".json"},
        {L"application/javascript", L".js"},
        {L"application/pdf", L".pdf"},
        {L"application/zip", L".zip"},
        {L"application/x-zip-compressed", L".zip"},
        {L"application/x-7z-compressed", L".7z"},
        {L"application/x-rar-compressed", L".rar"},
        {L"application/x-tar", L".tar"},
        {L"application/gzip", L".gz"},
        {L"application/x-iso9660-image", L".iso"},
        {L"application/vnd.android.package-archive", L".apk"},
        {L"application/x-msdownload", L".exe"},
        {L"application/vnd.microsoft.portable-executable", L".exe"},
        {L"application/octet-stream", L".bin"},
        {L"application/msword", L".doc"},
        {L"application/vnd.openxmlformats-officedocument.wordprocessingml.document", L".docx"},
        {L"application/vnd.ms-excel", L".xls"},
        {L"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", L".xlsx"},
        {L"application/vnd.ms-powerpoint", L".ppt"},
        {L"application/vnd.openxmlformats-officedocument.presentationml.presentation", L".pptx"},
        {L"image/jpeg", L".jpg"},
        {L"image/png", L".png"},
        {L"image/gif", L".gif"},
        {L"image/webp", L".webp"},
        {L"image/svg+xml", L".svg"},
        {L"image/bmp", L".bmp"},
        {L"image/avif", L".avif"},
        {L"image/x-icon", L".ico"},
        {L"video/mp4", L".mp4"},
        {L"video/webm", L".webm"},
        {L"audio/mpeg", L".mp3"},
        {L"audio/flac", L".flac"},
        {L"audio/ogg", L".ogg"},
        {L"audio/wav", L".wav"},
    };
    for (const auto& m : kMap) {
        if (ct == m.type) return m.ext;
    }
    return L"";
}

std::wstring Choose(const std::wstring& originalUrl, const std::wstring& finalUrl,
                    const std::wstring& contentDisposition, const std::wstring& contentType) {
    std::wstring name = FromContentDisposition(contentDisposition);
    if (name.empty()) name = util::UrlLastSegment(finalUrl);
    if (name.empty()) name = util::UrlLastSegment(originalUrl);
    name = util::SanitizeFileName(name);

    std::wstring ext = ExtensionForContentType(contentType);
    if (!ext.empty() && name.find(L'.') == std::wstring::npos) {
        name = util::SanitizeFileName((name.empty() ? L"download" : name) + ext);
    }
    if (name.empty()) name = L"download.bin";
    return name;
}

}  // namespace filename
}  // namespace tg
