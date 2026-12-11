#include "grab.h"

#include <algorithm>
#include <atomic>
#include <cctype>
#include <chrono>
#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <cwchar>
#include <cwctype>
#include <deque>
#include <filesystem>
#include <iostream>
#include <map>
#include <set>
#include <string>
#include <thread>
#include <vector>

#include "downloader.h"
#include "http_client.h"
#include "util.h"
#include "version.h"

namespace fs = std::filesystem;

namespace tg {
namespace {

std::string Trim(const std::string& s) {
    size_t a = s.find_first_not_of(" \t\r\n");
    size_t b = s.find_last_not_of(" \t\r\n");
    if (a == std::string::npos) return "";
    return s.substr(a, b - a + 1);
}

std::string Lower(std::string s) {
    for (char& c : s) c = (char)std::tolower((unsigned char)c);
    return s;
}

std::wstring WLower(std::wstring s) {
    for (wchar_t& c : s) c = (wchar_t)std::towlower(c);
    return s;
}

struct UrlParts {
    std::string scheme;
    std::string authority;
    std::string host;
    std::string path;  // starts with '/', query/fragment stripped
    bool ok = false;
};

bool ParseUrl(const std::string& url, UrlParts& out) {
    out = UrlParts{};
    size_t s = url.find("://");
    if (s == std::string::npos) return false;
    out.scheme = Lower(url.substr(0, s));
    if (out.scheme != "http" && out.scheme != "https") return false;
    size_t a = s + 3;
    size_t e = url.find_first_of("/?#", a);
    out.authority = url.substr(a, e == std::string::npos ? std::string::npos : e - a);
    if (out.authority.empty()) return false;
    size_t at = out.authority.rfind('@');
    if (at != std::string::npos) out.authority = out.authority.substr(at + 1);
    std::string hostport = Lower(out.authority);
    if (!hostport.empty() && hostport[0] == '[') {
        size_t close = hostport.find(']');
        out.host = close == std::string::npos ? hostport : hostport.substr(0, close + 1);
    } else {
        size_t colon = hostport.rfind(':');
        out.host = colon == std::string::npos ? hostport : hostport.substr(0, colon);
    }
    if (e == std::string::npos) {
        out.path = "/";
    } else {
        if (url[e] == '/' || url[e] == '?') {
            size_t cut = url.find_first_of("?#", e);
            std::string path = url.substr(e, cut == std::string::npos ? std::string::npos : cut - e);
            out.path = path.empty() ? "/" : path;
        } else {
            out.path = "/";
        }
    }
    out.ok = true;
    return true;
}

std::string NormalizedAuthority(const UrlParts& u) {
    std::string a = u.authority;
    std::string suffix = u.scheme == "https" ? ":443" : ":80";
    if (a.size() > suffix.size() &&
        Lower(a.substr(a.size() - suffix.size())) == suffix)
        a.resize(a.size() - suffix.size());
    return Lower(a);
}

std::string UrlLastComponent(const UrlParts& u) {
    std::string path = u.path;
    if (!path.empty() && path.back() == '/') return "";
    size_t slash = path.rfind('/');
    return slash == std::string::npos ? path : path.substr(slash + 1);
}

std::string ExtOf(const std::string& url) {
    UrlParts u;
    if (!ParseUrl(url, u)) return "";
    std::string name = Lower(UrlLastComponent(u));
    size_t dot = name.rfind('.');
    if (dot == std::string::npos || dot + 1 >= name.size()) return "";
    return name.substr(dot + 1);
}

bool IsHtmlExt(const std::string& ext) {
    static const std::set<std::string> kHtml = {"html", "htm", "shtml", "xhtml", "php",
                                                "asp", "aspx", "jsp", "do", "cgi"};
    return kHtml.count(ext) > 0;
}

bool IsPageCandidate(const std::string& url) {
    UrlParts u;
    if (!ParseUrl(url, u)) return false;
    if (!u.path.empty() && u.path.back() == '/') return true;
    std::string name = UrlLastComponent(u);
    size_t dot = name.rfind('.');
    if (dot == std::string::npos) return true;  // extensionless routes
    return IsHtmlExt(Lower(name.substr(dot + 1)));
}

// Default "file-like" extensions. Images/CSS/JS are intentionally excluded:
// mirroring every icon or stylesheet is rarely wanted; pass --accept "*" or an
// explicit list to include them.
bool DefaultAssetExt(const std::string& ext) {
    static const std::set<std::string> kExt = {
        "zip", "7z", "rar", "tar", "gz", "xz", "bz2", "iso", "img", "exe", "msi",
        "apk", "dmg", "deb", "rpm", "bin", "pdf", "epub", "mobi", "azw3",
        "mp4", "mkv", "webm", "flv", "avi", "mov", "wmv", "m4s", "m3u8", "mpd",
        "mp3", "flac", "wav", "m4a", "aac", "ogg", "opus",
        "doc", "docx", "xls", "xlsx", "ppt", "pptx", "txt", "csv"};
    return kExt.count(ext) > 0;
}

std::string HtmlDecode(const std::string& in) {
    std::string out;
    out.reserve(in.size());
    for (size_t i = 0; i < in.size(); ++i) {
        if (in[i] != '&') {
            out += in[i];
            continue;
        }
        size_t semi = in.find(';', i + 1);
        if (semi == std::string::npos || semi - i > 12) {
            out += in[i];
            continue;
        }
        std::string ent = in.substr(i + 1, semi - i - 1);
        if (ent == "amp") out += '&';
        else if (ent == "lt") out += '<';
        else if (ent == "gt") out += '>';
        else if (ent == "quot") out += '"';
        else if (ent == "apos") out += '\'';
        else if (!ent.empty() && ent[0] == '#') {
            long code = 0;
            if (ent.size() > 1 && (ent[1] == 'x' || ent[1] == 'X'))
                code = strtol(ent.c_str() + 2, nullptr, 16);
            else
                code = strtol(ent.c_str() + 1, nullptr, 10);
            if (code > 0 && code < 128) out += (char)code;
        } else {
            out += in.substr(i, semi - i + 1);
        }
        i = semi;
    }
    return out;
}

// Extracts href/src attribute values from static HTML. Only a lightweight
// scanner, not a full HTML parser: that is enough for link discovery and keeps
// the downloader free of dependencies.
void ExtractLinks(const std::string& html, std::vector<std::string>& out) {
    const std::string low = Lower(html);
    for (const char* attr : {"href", "src"}) {
        const size_t n = strlen(attr);
        size_t pos = 0;
        while (pos < low.size()) {
            pos = low.find(attr, pos);
            if (pos == std::string::npos) break;
            const size_t start = pos;
            const size_t p = start + n;
            pos = p;
            const bool boundary =
                start == 0 ||
                !(isalnum((unsigned char)low[start - 1]) || low[start - 1] == '-' ||
                  low[start - 1] == '_');
            if (!boundary) continue;
            size_t q = p;
            while (q < low.size() && isspace((unsigned char)low[q])) ++q;
            if (q >= low.size() || low[q] != '=') continue;
            ++q;
            while (q < low.size() && isspace((unsigned char)low[q])) ++q;
            if (q >= low.size()) break;
            std::string value;
            const char quote = html[q];
            if (quote == '"' || quote == '\'') {
                size_t end = html.find(quote, q + 1);
                if (end == std::string::npos) break;
                value = html.substr(q + 1, end - q - 1);
                pos = end + 1;
            } else {
                size_t end = q;
                while (end < html.size() && !isspace((unsigned char)html[end]) &&
                       html[end] != '>')
                    ++end;
                value = html.substr(q, end - q);
                pos = end;
            }
            value = Trim(HtmlDecode(value));
            if (!value.empty()) out.push_back(value);
        }
    }
}

bool IsHttpUrl(const std::string& url) {
    return url.rfind("http://", 0) == 0 || url.rfind("https://", 0) == 0;
}

std::string StripFragment(const std::string& url) {
    size_t hash = url.find('#');
    return hash == std::string::npos ? url : url.substr(0, hash);
}

bool HasHeader(const HeaderList& headers, const std::string& name) {
    for (const auto& kv : headers)
        if (Lower(kv.first) == Lower(name)) return true;
    return false;
}

HeaderList WithReferer(const HeaderList& base, const std::string& referer) {
    HeaderList h = base;
    if (!referer.empty() && !HasHeader(h, "referer")) h.emplace_back("Referer", referer);
    return h;
}

uint64_t ParseSize(const std::wstring& text) {
    if (text.empty()) return 0;
    wchar_t* end = nullptr;
    unsigned long long value = wcstoull(text.c_str(), &end, 10);
    uint64_t mult = 1;
    if (end && *end) {
        std::wstring unit = WLower(end);
        if (unit == L"k" || unit == L"kb" || unit == L"kib") mult = 1024ull;
        else if (unit == L"m" || unit == L"mb" || unit == L"mib") mult = 1024ull * 1024;
        else if (unit == L"g" || unit == L"gb" || unit == L"gib") mult = 1024ull * 1024 * 1024;
    }
    return (uint64_t)value * mult;
}

void SplitExtList(const std::wstring& value, std::vector<std::string>& out) {
    std::string s = util::W2U8(value);
    std::string cur;
    for (char c : s) {
        if (c == ',' || c == ';' || c == ' ') {
            if (!cur.empty()) {
                out.push_back(Lower(cur));
                cur.clear();
            }
        } else {
            cur += c;
        }
    }
    if (!cur.empty()) out.push_back(Lower(cur));
    for (auto& e : out) {
        while (!e.empty() && e[0] == '.') e.erase(e.begin());
    }
}

bool AcceptAsset(const GrabOptions& o, const std::string& url) {
    const std::string ext = ExtOf(url);
    if (ext.empty()) return false;
    for (const auto& r : o.reject)
        if (r == ext) return false;
    if (o.accept.empty()) return DefaultAssetExt(ext);
    for (const auto& a : o.accept) {
        if (a == "*") return !IsHtmlExt(ext);
        if (a == ext) return true;
    }
    return false;
}

std::wstring OutputPathFor(const GrabOptions& o, const std::string& url) {
    UrlParts u;
    if (!ParseUrl(url, u)) return L"";
    std::string hostDir = u.authority;
    std::replace(hostDir.begin(), hostDir.end(), ':', '_');
    std::wstring hostW = util::SanitizeFileName(util::U82W(hostDir));
    if (hostW.empty()) hostW = L"site";
    fs::path root = o.dir.empty() ? fs::current_path() : fs::path(o.dir);
    fs::path p = root / hostW;
    bool trailingSlash = !u.path.empty() && u.path.back() == '/';
    std::vector<std::string> segs;
    std::string cur;
    for (size_t i = 0; i <= u.path.size(); ++i) {
        if (i == u.path.size() || u.path[i] == '/') {
            if (!cur.empty()) segs.push_back(cur);
            cur.clear();
        } else {
            cur += u.path[i];
        }
    }
    for (const auto& raw : segs) {
        std::wstring w = util::SanitizeFileName(util::U82W(util::UrlDecode(raw)));
        if (!w.empty() && w != L"." && w != L"..") p /= w;
    }
    std::wstring last = p.filename().wstring();
    if (trailingSlash || last.empty() || u.path == "/") p /= L"index.bin";
    return p.wstring();
}

bool FetchPage(HttpClient& http, const std::string& url, const HeaderList& headers,
               std::string& html, std::string& err) {
    html.clear();
    constexpr size_t kMaxPage = 8u << 20;
    std::atomic<bool> cancel{false};
    return http.FetchStream(
        util::U82W(url),
        [&](const char* p, size_t n) {
            if (html.size() + n > kMaxPage) return false;
            html.append(p, n);
            return true;
        },
        cancel, err, headers);
}

void PrintGrabUsage() {
    std::cout
        << "Usage:\n"
        << "  turboget grab <url> [grab options] [download options]\n"
        << "\n"
        << "Grab options:\n"
        << "      --depth <n>          Link-follow depth for HTML pages (default 1, 0 = start page only)\n"
        << "      --accept <ext,..|*>  File types to download (default: archives/media/docs); * = all\n"
        << "      --reject <ext,..>    Never download these extensions\n"
        << "      --min-size <n[K|M]>  Skip files smaller than this (needs a probe)\n"
        << "      --max-size <n[K|M]>  Skip files larger than this\n"
        << "      --max-pages <n>      Stop after crawling n HTML pages (default 100)\n"
        << "      --max-files <n>      Stop after finding n files (default 200)\n"
        << "      --any-host           Follow links to other hosts (default: same host only)\n"
        << "      --dir <path>         Output root (default: current directory)\n"
        << "\n"
        << "Download options: -t/--threads, --retries, --limit, --proxy, --cookie,\n"
        << "      --header, --user, -f/--force (overwrite), -q/--quiet\n"
        << "\n"
        << "Files are mirrored as <dir>/<host>/<url path>; existing files are skipped unless -f.\n"
        << "Only static HTML is crawled (no JavaScript); one file is downloaded at a time,\n"
        << "each using the configured number of connections.\n";
}

bool ParseArgs(int argc, wchar_t** argv, GrabOptions& o, int& exitCode) {
    exitCode = 0;
    for (int i = 2; i < argc; ++i) {
        std::wstring arg = argv[i];
        std::wstring key = arg;
        std::wstring inlineVal;
        bool hasInline = false;
        size_t eq = arg.find(L'=');
        if (arg.rfind(L"--", 0) == 0 && eq != std::wstring::npos) {
            key = arg.substr(0, eq);
            inlineVal = arg.substr(eq + 1);
            hasInline = true;
        }
        auto take = [&](std::wstring& out) -> bool {
            if (hasInline) {
                out = inlineVal;
                return true;
            }
            if (i + 1 < argc) {
                out = argv[++i];
                return true;
            }
            return false;
        };
        if (key == L"-h" || key == L"--help") {
            PrintGrabUsage();
            exitCode = 0;
            return false;
        } else if (key == L"--depth") {
            std::wstring v;
            if (!take(v)) { exitCode = 2; return false; }
            o.depth = std::max(0, std::min(10, _wtoi(v.c_str())));
        } else if (key == L"--max-pages") {
            std::wstring v;
            if (!take(v)) { exitCode = 2; return false; }
            o.maxPages = std::max(1, std::min(5000, _wtoi(v.c_str())));
        } else if (key == L"--max-files") {
            std::wstring v;
            if (!take(v)) { exitCode = 2; return false; }
            o.maxFiles = std::max(1, std::min(5000, _wtoi(v.c_str())));
        } else if (key == L"--accept") {
            std::wstring v;
            if (!take(v)) { exitCode = 2; return false; }
            SplitExtList(v, o.accept);
        } else if (key == L"--reject") {
            std::wstring v;
            if (!take(v)) { exitCode = 2; return false; }
            SplitExtList(v, o.reject);
        } else if (key == L"--min-size") {
            std::wstring v;
            if (!take(v)) { exitCode = 2; return false; }
            o.minSize = ParseSize(v);
        } else if (key == L"--max-size") {
            std::wstring v;
            if (!take(v)) { exitCode = 2; return false; }
            o.maxSize = ParseSize(v);
        } else if (key == L"--dir") {
            if (!take(o.dir)) { exitCode = 2; return false; }
        } else if (key == L"--any-host") {
            o.anyHost = true;
        } else if (key == L"-t" || key == L"--threads") {
            std::wstring v;
            if (!take(v)) { exitCode = 2; return false; }
            o.threads = std::max(1, std::min(32, _wtoi(v.c_str())));
        } else if (key == L"--retries") {
            std::wstring v;
            if (!take(v)) { exitCode = 2; return false; }
            o.retries = std::max(0, std::min(20, _wtoi(v.c_str())));
        } else if (key == L"--limit") {
            std::wstring v;
            if (!take(v)) { exitCode = 2; return false; }
            o.limitBps = (uint64_t)std::max(0, _wtoi(v.c_str())) * 1024;
        } else if (key == L"--proxy") {
            if (!take(o.proxy)) { exitCode = 2; return false; }
        } else if (key == L"--cookie") {
            std::wstring v;
            if (!take(v)) { exitCode = 2; return false; }
            std::string cookie = util::W2U8(v);
            if (cookie.find_first_of("\r\n") == std::string::npos)
                o.headers.emplace_back("Cookie", cookie);
        } else if (key == L"--header") {
            std::wstring v;
            if (!take(v)) { exitCode = 2; return false; }
            std::string raw = util::W2U8(v);
            size_t colon = raw.find(':');
            if (colon != std::string::npos && colon > 0) {
                std::string name = Trim(raw.substr(0, colon));
                std::string value = Trim(raw.substr(colon + 1));
                if (!name.empty() && value.find_first_of("\r\n") == std::string::npos)
                    o.headers.emplace_back(name, value);
            }
        } else if (key == L"--user") {
            std::wstring v;
            if (!take(v)) { exitCode = 2; return false; }
            size_t colon = v.find(L':');
            if (colon != std::wstring::npos) {
                o.authUser = v.substr(0, colon);
                o.authPass = v.substr(colon + 1);
            }
        } else if (key == L"-f" || key == L"--force") {
            o.force = true;
        } else if (key == L"-q" || key == L"--quiet") {
            o.quiet = true;
        } else if (!key.empty() && key[0] == L'-') {
            std::cerr << "[grab] ERROR: unknown option " << util::W2U8(key) << "\n";
            PrintGrabUsage();
            exitCode = 2;
            return false;
        } else if (o.url.empty()) {
            o.url = util::W2U8(arg);
        } else {
            std::cerr << "[grab] ERROR: only one start URL is supported\n";
            exitCode = 2;
            return false;
        }
    }
    if (o.url.empty()) {
        PrintGrabUsage();
        exitCode = 2;
        return false;
    }
    if (!IsHttpUrl(o.url)) {
        std::cerr << "[grab] ERROR: start URL must be http(s)\n";
        exitCode = 2;
        return false;
    }
    return true;
}

}  // namespace

uint64_t ParseSizeText(const std::wstring& text) { return ParseSize(text); }

std::vector<std::string> ParseExtList(const std::wstring& text) {
    std::vector<std::string> out;
    SplitExtList(text, out);
    return out;
}

std::wstring GrabDestinationRoot(const std::string& url, const std::wstring& dir) {
    UrlParts u;
    if (!ParseUrl(url, u)) return dir;
    std::string hostDir = u.authority;
    std::replace(hostDir.begin(), hostDir.end(), ':', '_');
    std::wstring hostW = util::SanitizeFileName(util::U82W(hostDir));
    if (hostW.empty()) hostW = L"site";
    fs::path root = dir.empty() ? fs::current_path() : fs::path(dir);
    return (root / hostW).wstring();
}

int RunGrab(GrabOptions o, const std::atomic<bool>& cancel, const GrabObserver& observer,
            GrabSummary& summary, std::string& error) {
    std::string err;
    HttpClient http;
    if (!http.Init(err, o.proxy)) {
        error = "HTTP init failed: " + err;
        std::cerr << "[grab] ERROR: " << error << "\n";
        return 1;
    }
    if (!o.authUser.empty()) http.SetAuth(o.authUser, o.authPass);

    if (!HasHeader(o.headers, "user-agent"))
        o.headers.emplace_back("User-Agent", std::string("TurboGet/") + kVersion);
    if (!HasHeader(o.headers, "accept"))
        o.headers.emplace_back("Accept", "text/html,*/*;q=0.8");

    UrlParts start;
    if (!ParseUrl(o.url, start)) {
        error = "invalid URL";
        std::cerr << "[grab] ERROR: invalid URL\n";
        return 2;
    }
    const std::string startAuthority = NormalizedAuthority(start);

    struct PageRef {
        std::string url;
        int depth = 0;
        std::string referer;
    };
    std::deque<PageRef> pages;
    std::set<std::string> visitedPages;
    std::vector<std::string> assets;
    std::set<std::string> assetSeen;
    std::map<std::string, std::string> assetReferer;
    std::set<std::wstring> outputs;
    int pagesFetched = 0;
    int filesFound = 0;

    auto addAsset = [&](const std::string& url, const std::string& referer) {
        if ((int)assets.size() >= o.maxFiles) return;
        if (!assetSeen.insert(url).second) return;
        assets.push_back(url);
        assetReferer[url] = referer;
        ++filesFound;
    };

    // If the start URL is a file, grab behaves like a single download.
    if (!IsPageCandidate(o.url)) {
        addAsset(o.url, "");
    } else {
        pages.push_back({o.url, 0, ""});
    }

    while (!pages.empty() && pagesFetched < o.maxPages) {
        if (cancel) break;
        PageRef page = pages.front();
        pages.pop_front();
        if (!visitedPages.insert(page.url).second) continue;
        ++pagesFetched;
        std::string html;
        std::string ferr;
        HeaderList h = WithReferer(o.headers, page.referer);
        if (!FetchPage(http, page.url, h, html, ferr)) {
            if (!o.quiet)
                PrintLine("[grab] Page failed: " + page.url + " (" + ferr + ")");
            if (observer.onCrawl) observer.onCrawl(pagesFetched, filesFound, page.url);
            continue;
        }
        std::vector<std::string> links;
        ExtractLinks(html, links);
        if (!o.quiet)
            PrintLine("[grab] Page " + std::to_string(pagesFetched) + ": " + page.url + " (" +
                      std::to_string(links.size()) + " links)");
        if (observer.onCrawl) observer.onCrawl(pagesFetched, filesFound, page.url);
        for (auto& raw : links) {
            if (cancel) break;
            std::string link = Trim(raw);
            if (link.empty() || link[0] == '#') continue;
            std::string low = Lower(link);
            if (low.rfind("mailto:", 0) == 0 || low.rfind("javascript:", 0) == 0 ||
                low.rfind("data:", 0) == 0 || low.rfind("tel:", 0) == 0)
                continue;
            if (!IsHttpUrl(link)) link = util::ResolveUrl(page.url, link);
            link = StripFragment(link);
            UrlParts lp;
            if (!ParseUrl(link, lp)) continue;
            if (!o.anyHost && NormalizedAuthority(lp) != startAuthority) continue;
            if (IsPageCandidate(link)) {
                if (page.depth + 1 <= o.depth) {
                    if (visitedPages.size() + pages.size() < (size_t)o.maxPages * 2)
                        pages.push_back({link, page.depth + 1, page.url});
                }
            } else if (AcceptAsset(o, link)) {
                addAsset(link, page.url);
            }
        }
    }

    if (!o.quiet) {
        PrintLine("[grab] Crawled " + std::to_string(pagesFetched) + " page(s), found " +
                  std::to_string(filesFound) + " file(s)");
    }
    if (observer.onCrawlDone) observer.onCrawlDone(pagesFetched, filesFound);

    int saved = 0, skipped = 0, skippedExisting = 0, failed = 0;
    uint64_t totalBytes = 0;
    bool cancelled = cancel.load();
    for (size_t ai = 0; ai < assets.size(); ++ai) {
        if (cancel) {
            cancelled = true;
            break;
        }
        const std::string& url = assets[ai];
        std::wstring out = OutputPathFor(o, url);
        if (out.empty()) {
            ++skipped;
            continue;
        }
        std::wstring key = WLower(out);
        if (!outputs.insert(key).second) {
            ++skipped;
            continue;
        }
        std::error_code ec;
        if (fs::exists(fs::path(out), ec)) {
            const std::wstring statePath = out + L".tgstate";
            if (o.force) {
                fs::remove(fs::path(out), ec);
                fs::remove(fs::path(statePath), ec);
            } else if (!fs::exists(fs::path(statePath), ec)) {
                ++skippedExisting;
                if (!o.quiet) PrintLine("[grab] Skip (exists): " + util::W2U8(out));
                continue;
            }
            // A .tgstate means an interrupted download: fall through and resume.
        }

        HeaderList headers = WithReferer(o.headers, assetReferer[url]);
        if (o.minSize || o.maxSize) {
            ProbeResult pr = http.Probe(util::U82W(url), headers);
            if (pr.ok && pr.hasSize) {
                if ((o.minSize && pr.size < o.minSize) ||
                    (o.maxSize && pr.size > o.maxSize)) {
                    ++skipped;
                    if (!o.quiet)
                        PrintLine("[grab] Skip (size " + util::FormatBytes(pr.size) +
                                  "): " + url);
                    continue;
                }
            }
        }

        fs::create_directories(fs::path(out).parent_path(), ec);
        if (observer.onFileStart)
            observer.onFileStart((int)ai + 1, (int)assets.size(), url, out);
        DownloadOptions dl;
        dl.url = util::U82W(url);
        dl.urlUtf8 = url;
        dl.outputPath = out;
        dl.force = o.force;
        dl.quiet = true;
        dl.threads = o.threads;
        dl.retries = o.retries;
        dl.limitBytesPerSec = o.limitBps;
        dl.extraHeaders = headers;
        const uint64_t baseBytes = totalBytes;
        dl.onProgress = [&](uint64_t fileDone, uint64_t) {
            if (observer.onBytes) observer.onBytes(baseBytes + fileDone);
        };
        Downloader downloader(http, dl);
        DownloadResult r;
        {
            // Run the file in a helper thread so a pause request can cancel the
            // active transfer promptly instead of waiting for it to finish.
            std::atomic<bool> finished{false};
            std::thread runner([&]() {
                r = downloader.Run();
                finished.store(true);
            });
            while (!finished.load() && !cancel)
                std::this_thread::sleep_for(std::chrono::milliseconds(40));
            if (cancel && !finished.load()) {
                downloader.Cancel();
                cancelled = true;
            }
            runner.join();
        }
        if (r.ok) {
            ++saved;
            totalBytes += r.size;
            if (observer.onBytes) observer.onBytes(totalBytes);
            PrintLine("[grab] Saved: " + util::W2U8(out) + " (" + util::FormatBytes(r.size) + ")");
            if (!r.note.empty()) PrintLine("[grab] Note: " + r.note);
        } else if (cancelled) {
            // A cancelled single-stream transfer leaves a partial file without
            // .tgstate; drop it so the resumed grab downloads it again instead
            // of treating it as already complete. Segmented transfers keep
            // their .tgstate and resume from there.
            std::error_code ec2;
            if (!fs::exists(fs::path(out + L".tgstate"), ec2)) fs::remove(fs::path(out), ec2);
        } else {
            ++failed;
            std::cerr << "[grab] Failed: " << url << " (" << r.error << ")\n";
        }
        if (observer.onFileDone) observer.onFileDone(r.ok, r.error);
    }

    summary.pages = pagesFetched;
    summary.found = filesFound;
    summary.saved = saved;
    summary.skippedExisting = skippedExisting;
    summary.skipped = skipped;
    summary.failed = failed;
    summary.cancelled = cancelled;
    if (cancelled && !o.quiet) PrintLine("[grab] Cancelled");
    PrintLine("[grab] Done: " + std::to_string(saved) + " saved, " +
              std::to_string(skippedExisting) + " already existed, " +
              std::to_string(skipped) + " skipped, " + std::to_string(failed) + " failed");
    return 0;
}

int RunGrabCli(int argc, wchar_t** argv) {
    GrabOptions o;
    int exitCode = 0;
    if (!ParseArgs(argc, argv, o, exitCode)) return exitCode;
    std::atomic<bool> cancel{false};
    GrabSummary summary;
    std::string error;
    int rc = RunGrab(o, cancel, GrabObserver{}, summary, error);
    if (rc != 0) return rc;
    return summary.failed > 0 ? 5 : 0;
}

}  // namespace tg
