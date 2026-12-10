#include "hls.h"

#include <windows.h>
#include <bcrypt.h>

#include <algorithm>
#include <cctype>
#include <chrono>
#include <cstdio>
#include <cstdlib>
#include <cwctype>
#include <filesystem>
#include <fstream>
#include <map>
#include <mutex>
#include <set>
#include <sstream>
#include <vector>

#include "ratelimit.h"
#include "sha256.h"
#include "util.h"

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

// Resolve a (possibly relative) playlist reference against a base URL.
std::string ResolveUrl(const std::string& base, const std::string& ref) {
    if (ref.empty()) return base;
    if (ref.rfind("http://", 0) == 0 || ref.rfind("https://", 0) == 0) return ref;
    size_t schemeEnd = base.find("://");
    if (schemeEnd == std::string::npos) return ref;
    std::string scheme = base.substr(0, schemeEnd);
    size_t authStart = schemeEnd + 3;
    size_t pathStart = base.find('/', authStart);
    std::string origin = base.substr(0, pathStart == std::string::npos ? base.size() : pathStart);
    if (ref[0] == '#') return base;
    if (ref[0] == '?') {
        std::string path = pathStart == std::string::npos ? "/" : base.substr(pathStart);
        size_t q = path.find('?');
        if (q != std::string::npos) path.resize(q);
        return origin + path + ref;
    }
    if (ref.rfind("//", 0) == 0) return scheme + ":" + ref;
    std::string path;
    if (ref[0] == '/') {
        path = ref;
    } else {
        std::string basePath = pathStart == std::string::npos ? "/" : base.substr(pathStart);
        size_t q = basePath.find('?');
        if (q != std::string::npos) basePath.resize(q);
        size_t slash = basePath.rfind('/');
        std::string dir = slash == std::string::npos ? "/" : basePath.substr(0, slash + 1);
        path = dir + ref;
    }
    // Normalize "." and ".." path segments, keeping any query/fragment.
    std::string suffix;
    size_t cut = path.find_first_of("?#");
    if (cut != std::string::npos) {
        suffix = path.substr(cut);
        path.resize(cut);
    }
    std::vector<std::string> parts;
    size_t i = 0;
    while (i <= path.size()) {
        size_t j = path.find('/', i);
        std::string part = path.substr(i, j == std::string::npos ? std::string::npos : j - i);
        if (part == "..") {
            if (!parts.empty()) parts.pop_back();
        } else if (!part.empty() && part != ".") {
            parts.push_back(part);
        }
        if (j == std::string::npos) break;
        i = j + 1;
    }
    std::string out = "/";
    for (size_t k = 0; k < parts.size(); ++k) {
        if (k) out += "/";
        out += parts[k];
    }
    return origin + out + suffix;
}

std::map<std::string, std::string> ParseAttrs(const std::string& text) {
    std::map<std::string, std::string> out;
    size_t i = 0;
    while (i < text.size()) {
        size_t eq = text.find('=', i);
        if (eq == std::string::npos) break;
        std::string key = Trim(text.substr(i, eq - i));
        size_t v = eq + 1;
        std::string value;
        if (v < text.size() && text[v] == '"') {
            size_t end = text.find('"', v + 1);
            if (end == std::string::npos) break;
            value = text.substr(v + 1, end - v - 1);
            i = end + 1;
            if (i < text.size() && text[i] == ',') ++i;
        } else {
            size_t comma = text.find(',', v);
            value = Trim(text.substr(v, comma == std::string::npos ? std::string::npos : comma - v));
            i = comma == std::string::npos ? text.size() : comma + 1;
        }
        out[Lower(key)] = value;
    }
    return out;
}

bool FetchBytes(HttpClient& http, const std::string& url, bool hasRange, uint64_t off,
                uint64_t len, std::vector<unsigned char>& data, std::atomic<bool>& cancel,
                std::string& err) {
    data.clear();
    auto sink = [&](const char* p, size_t n) {
        data.insert(data.end(), (const unsigned char*)p, (const unsigned char*)p + n);
        return true;
    };
    if (hasRange) return http.FetchRange(util::U82W(url), off, off + len - 1, sink, cancel, err, {});
    return http.FetchStream(util::U82W(url), sink, cancel, err, {});
}

bool FetchText(HttpClient& http, const std::string& url, std::string& out,
               std::atomic<bool>& cancel, std::string& err) {
    out.clear();
    return http.FetchStream(
        util::U82W(url),
        [&](const char* p, size_t n) {
            out.append(p, n);
            return true;
        },
        cancel, err, {});
}

struct Segment {
    std::string url;
    double duration = 0.0;
    bool byteRange = false;
    uint64_t offset = 0;
    uint64_t length = 0;
};

struct KeyInfo {
    bool present = false;
    bool aes = false;
    std::string uri;
    std::vector<unsigned char> iv;  // 16 bytes when explicit
    bool hasIv = false;
};

struct MediaPlaylist {
    std::vector<Segment> segments;
    KeyInfo key;
    std::string mapUri;
    double totalDuration = 0.0;
    uint64_t mediaSequence = 0;
    bool endList = false;
};

bool IsMasterPlaylist(const std::string& text) {
    return text.find("#EXT-X-STREAM-INF") != std::string::npos;
}

bool PickVariant(const std::string& text, const std::string& baseUrl, std::string& variantUrl,
                 double& bandwidth, std::string& err) {
    std::istringstream in(text);
    std::string line;
    double best = -1;
    bandwidth = 0;
    bool expectUri = false;
    double pending = 0;
    while (std::getline(in, line)) {
        line = Trim(line);
        if (line.rfind("#EXT-X-STREAM-INF:", 0) == 0) {
            auto attrs = ParseAttrs(line.substr(18));
            auto it = attrs.find("bandwidth");
            pending = it == attrs.end() ? 0 : atof(it->second.c_str());
            expectUri = true;
            continue;
        }
        if (expectUri && !line.empty() && line[0] != '#') {
            if (pending > best) {
                best = pending;
                bandwidth = pending;
                variantUrl = ResolveUrl(baseUrl, line);
            }
            expectUri = false;
        }
    }
    if (variantUrl.empty()) {
        err = "master playlist has no variants";
        return false;
    }
    return true;
}

bool ParseMediaPlaylist(const std::string& text, const std::string& baseUrl, MediaPlaylist& m,
                        std::string& err) {
    std::istringstream in(text);
    std::string line;
    double pendingDuration = 0.0;
    bool pendingRange = false;
    uint64_t pendingLen = 0, pendingOff = 0;
    bool havePendingOff = false;
    uint64_t lastRangeEnd = 0;
    std::string lastRangeUrl;

    while (std::getline(in, line)) {
        line = Trim(line);
        if (line.empty()) continue;
        if (line.rfind("#EXT-X-STREAM-INF", 0) == 0) {
            err = "unexpected master playlist";
            return false;
        }
        if (line == "#EXT-X-ENDLIST") {
            m.endList = true;
            continue;
        }
        if (line.rfind("#EXT-X-MEDIA-SEQUENCE:", 0) == 0) {
            m.mediaSequence = strtoull(line.c_str() + 22, nullptr, 10);
            continue;
        }
        if (line.rfind("#EXT-X-KEY:", 0) == 0) {
            auto attrs = ParseAttrs(line.substr(11));
            std::string method = Lower(attrs["method"]);
            if (method == "none") {
                m.key = KeyInfo{};
            } else if (method == "aes-128") {
                if (m.key.present && m.key.uri != ResolveUrl(baseUrl, attrs["uri"])) {
                    err = "key rotation is not supported";
                    return false;
                }
                m.key.present = true;
                m.key.aes = true;
                m.key.uri = ResolveUrl(baseUrl, attrs["uri"]);
                auto ivIt = attrs.find("iv");
                if (ivIt != attrs.end() && !ivIt->second.empty()) {
                    std::string hex = Lower(ivIt->second);
                    if (hex.rfind("0x", 0) == 0) hex = hex.substr(2);
                    std::vector<unsigned char> iv;
                    for (size_t i = 0; i + 1 < hex.size(); i += 2) {
                        auto nib = [](char c) -> int {
                            if (c >= '0' && c <= '9') return c - '0';
                            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
                            return 0;
                        };
                        iv.push_back((unsigned char)((nib(hex[i]) << 4) | nib(hex[i + 1])));
                    }
                    m.key.iv.assign(16, 0);
                    if (iv.size() > 16) iv.erase(iv.begin(), iv.end() - 16);
                    std::copy(iv.begin(), iv.end(), m.key.iv.begin() + (16 - iv.size()));
                    m.key.hasIv = true;
                }
            } else {
                err = "encrypted HLS (SAMPLE-AES/DRM) is not supported";
                return false;
            }
            continue;
        }
        if (line.rfind("#EXT-X-MAP:", 0) == 0) {
            auto attrs = ParseAttrs(line.substr(11));
            if (!attrs["uri"].empty()) m.mapUri = ResolveUrl(baseUrl, attrs["uri"]);
            continue;
        }
        if (line.rfind("#EXT-X-BYTERANGE:", 0) == 0) {
            std::string v = line.substr(17);
            size_t at = v.find('@');
            pendingLen = strtoull(v.c_str(), nullptr, 10);
            if (at != std::string::npos) {
                pendingOff = strtoull(v.c_str() + at + 1, nullptr, 10);
                havePendingOff = true;
            } else {
                havePendingOff = false;
            }
            pendingRange = true;
            continue;
        }
        if (line.rfind("#EXTINF:", 0) == 0) {
            pendingDuration = atof(line.c_str() + 8);
            continue;
        }
        if (line[0] == '#') continue;

        Segment s;
        s.url = ResolveUrl(baseUrl, line);
        s.duration = pendingDuration;
        s.byteRange = pendingRange;
        if (pendingRange) {
            s.length = pendingLen;
            if (!havePendingOff && lastRangeUrl == s.url) s.offset = lastRangeEnd;
            else s.offset = pendingOff;
            lastRangeUrl = s.url;
            lastRangeEnd = s.offset + s.length;
        }
        m.segments.push_back(s);
        m.totalDuration += pendingDuration;
        pendingDuration = 0.0;
        pendingRange = false;
        pendingLen = pendingOff = 0;
    }
    if (m.segments.empty()) {
        err = "HLS playlist has no segments";
        return false;
    }
    if (!m.endList) {
        err = "live HLS playlists are not supported";
        return false;
    }
    return true;
}

bool AesCbcDecrypt(const std::vector<unsigned char>& key, const std::vector<unsigned char>& iv,
                   const std::vector<unsigned char>& in, std::vector<unsigned char>& out,
                   std::string& err) {
    if (key.size() != 16) {
        err = "HLS AES-128 key is not 16 bytes";
        return false;
    }
    BCRYPT_ALG_HANDLE alg = nullptr;
    BCRYPT_KEY_HANDLE kh = nullptr;
    auto cleanup = [&]() {
        if (kh) BCryptDestroyKey(kh);
        if (alg) BCryptCloseAlgorithmProvider(alg, 0);
    };
    NTSTATUS st = BCryptOpenAlgorithmProvider(&alg, BCRYPT_AES_ALGORITHM, nullptr, 0);
    if (st < 0) { cleanup(); err = "BCryptOpenAlgorithmProvider failed"; return false; }
    st = BCryptSetProperty(alg, BCRYPT_CHAINING_MODE, (PUCHAR)BCRYPT_CHAIN_MODE_CBC,
                           sizeof(BCRYPT_CHAIN_MODE_CBC), 0);
    if (st < 0) { cleanup(); err = "BCryptSetProperty(CBC) failed"; return false; }
    st = BCryptGenerateSymmetricKey(alg, &kh, nullptr, 0, (PUCHAR)key.data(), (ULONG)key.size(), 0);
    if (st < 0) { cleanup(); err = "BCryptGenerateSymmetricKey failed"; return false; }

    std::vector<unsigned char> ivCopy = iv;
    ULONG outLen = (ULONG)in.size() + 32;
    out.assign(outLen, 0);
    ULONG done = 0;
    st = BCryptDecrypt(kh, (PUCHAR)in.data(), (ULONG)in.size(), nullptr, ivCopy.data(), 16,
                       out.data(), outLen, &done, BCRYPT_BLOCK_PADDING);
    cleanup();
    if (st < 0) {
        err = "AES-128-CBC decrypt failed";
        return false;
    }
    out.resize(done);
    return true;
}

std::mutex g_nameMutex;
std::set<std::wstring> g_reservedNames;

std::wstring NameKey(const fs::path& p) {
    std::wstring s = p.wstring();
    std::transform(s.begin(), s.end(), s.begin(),
                   [](wchar_t c) { return (wchar_t)std::towlower(c); });
    return s;
}

std::wstring ReserveName(const fs::path& p) {
    std::lock_guard<std::mutex> lk(g_nameMutex);
    std::error_code ec;
    if (fs::exists(p, ec) || fs::exists(fs::path(p.wstring() + L".tgstate"), ec)) return L"";
    std::wstring key = NameKey(p);
    if (g_reservedNames.count(key)) return L"";
    g_reservedNames.insert(key);
    return key;
}

void ReleaseName(const std::wstring& key) {
    if (key.empty()) return;
    std::lock_guard<std::mutex> lk(g_nameMutex);
    g_reservedNames.erase(key);
}

std::vector<unsigned char> DefaultIv(uint64_t sequence) {
    std::vector<unsigned char> iv(16, 0);
    for (int i = 15; i >= 0 && sequence; --i) {
        iv[i] = (unsigned char)(sequence & 0xFF);
        sequence >>= 8;
    }
    return iv;
}

}  // namespace

bool LooksLikeHlsUrl(const std::wstring& url) {
    std::string u = Lower(util::W2U8(url));
    size_t cut = u.find_first_of("?#");
    if (cut != std::string::npos) u.resize(cut);
    return u.size() >= 5 && (u.find(".m3u8") != std::string::npos ||
                             (u.size() >= 4 && u.rfind(".m3u") == u.size() - 4));
}

DownloadResult DownloadHls(HttpClient& http, const DownloadOptions& opt,
                           std::atomic<bool>& cancel) {
    DownloadResult res;
    const auto t0 = std::chrono::steady_clock::now();
    auto stamp = [&]() {
        res.seconds = std::chrono::duration<double>(std::chrono::steady_clock::now() - t0).count();
    };
    std::string url = opt.urlUtf8.empty() ? util::W2U8(opt.url) : opt.urlUtf8;
    if (url.rfind("http", 0) != 0) {
        res.error = "invalid HLS URL";
        res.exitCode = 1;
        return res;
    }

    std::string playlist, err;
    if (!FetchText(http, url, playlist, cancel, err)) {
        res.error = "cannot fetch HLS playlist: " + err;
        stamp();
        return res;
    }
    double bandwidth = 0;
    if (IsMasterPlaylist(playlist)) {
        std::string variant;
        if (!PickVariant(playlist, url, variant, bandwidth, err)) {
            res.error = err;
            stamp();
            return res;
        }
        url = variant;
        if (!FetchText(http, url, playlist, cancel, err)) {
            res.error = "cannot fetch HLS variant playlist: " + err;
            stamp();
            return res;
        }
    }

    MediaPlaylist media;
    if (!ParseMediaPlaylist(playlist, url, media, err)) {
        res.error = err;
        stamp();
        return res;
    }

    // Resolve the output path.
    std::wstring output;
    std::wstring reservation;
    if (!opt.outputPath.empty()) {
        std::error_code ec;
        if (fs::exists(opt.outputPath, ec) && !opt.force) {
            res.error = "output file already exists (use --force to overwrite)";
            res.exitCode = 2;
            stamp();
            return res;
        }
        output = opt.outputPath;
        reservation = ReserveName(fs::path(output));
    } else {
        std::wstring name = util::FileNameFromUrl(opt.url);
        std::string n = Lower(util::W2U8(name));
        size_t dot = n.rfind('.');
        if (dot != std::string::npos) name = name.substr(0, dot);
        name += media.mapUri.empty() ? L".ts" : L".mp4";
        fs::path dir = opt.outputDir.empty() ? fs::current_path() : fs::path(opt.outputDir);
        fs::path desired = dir / name;
        std::wstring reserved = ReserveName(desired);
        if (reserved.empty()) {
            if (!opt.autoRename) {
                res.error = "output file already exists (use --force to overwrite)";
                res.exitCode = 2;
                stamp();
                return res;
            }
            std::wstring stem = desired.stem().wstring();
            std::wstring ext = desired.extension().wstring();
            for (int i = 1; i < 1000 && reserved.empty(); ++i) {
                fs::path candidate = dir / (stem + L" (" + std::to_wstring(i) + L")" + ext);
                reserved = ReserveName(candidate);
                if (!reserved.empty()) desired = candidate;
            }
            if (reserved.empty()) {
                res.error = "cannot allocate an output file name";
                stamp();
                return res;
            }
        }
        output = desired.wstring();
        reservation = reserved;
    }
    res.outputPath = output;
    if (opt.onOutput) opt.onOutput(output);

    std::ofstream file(fs::path(output), std::ios::binary | std::ios::trunc);
    if (!file) {
        ReleaseName(reservation);
        res.error = "cannot create output file";
        res.exitCode = 1;
        stamp();
        return res;
    }

    std::vector<unsigned char> aesKey;
    if (media.key.aes) {
        if (!FetchBytes(http, media.key.uri, false, 0, 0, aesKey, cancel, err)) {
            file.close();
            ReleaseName(reservation);
            res.error = "cannot fetch HLS AES key: " + err;
            stamp();
            return res;
        }
        if (aesKey.size() != 16) {
            file.close();
            ReleaseName(reservation);
            res.error = "HLS AES key is not 16 bytes";
            stamp();
            return res;
        }
    }

    uint64_t done = 0;
    uint64_t estimate = bandwidth > 0 && media.totalDuration > 0
                            ? (uint64_t)(bandwidth / 8.0 * media.totalDuration)
                            : 0;
    if (opt.onProgress) opt.onProgress(0, estimate);
    uint64_t firstSize = 0;
    RateLimiter limiter(opt.limitBytesPerSec);

    auto fetchOne = [&](const std::string& segUrl, bool hasRange, uint64_t off, uint64_t len,
                        const std::vector<unsigned char>& dataIv, std::vector<unsigned char>& data,
                        std::string& ferr) -> bool {
        if (!FetchBytes(http, segUrl, hasRange, off, len, data, cancel, ferr)) return false;
        if (media.key.aes) {
            std::vector<unsigned char> plain;
            if (!AesCbcDecrypt(aesKey, dataIv, data, plain, ferr)) return false;
            data.swap(plain);
        }
        return true;
    };

    if (!media.mapUri.empty()) {
        std::vector<unsigned char> data;
        std::vector<unsigned char> iv = media.key.hasIv ? media.key.iv : DefaultIv(media.mediaSequence);
        if (!fetchOne(media.mapUri, false, 0, 0, iv, data, err)) {
            file.close();
            ReleaseName(reservation);
            res.error = "cannot download HLS init segment: " + err;
            stamp();
            return res;
        }
        file.write((const char*)data.data(), (std::streamsize)data.size());
        limiter.Consume(data.size(), cancel);
        done += data.size();
    }

    for (size_t i = 0; i < media.segments.size(); ++i) {
        if (cancel.load()) {
            file.close();
            ReleaseName(reservation);
            res.cancelled = true;
            res.exitCode = 130;
            res.error = "interrupted; HLS downloads restart from the beginning";
            stamp();
            return res;
        }
        const Segment& s = media.segments[i];
        std::vector<unsigned char> data;
        std::vector<unsigned char> iv = media.key.hasIv
                                            ? media.key.iv
                                            : DefaultIv(media.mediaSequence + i);
        if (!fetchOne(s.url, s.byteRange, s.offset, s.length, iv, data, err)) {
            file.close();
            ReleaseName(reservation);
            res.error = "HLS segment " + std::to_string(i) + " failed: " + err;
            stamp();
            return res;
        }
        file.write((const char*)data.data(), (std::streamsize)data.size());
        if (!file) {
            file.close();
            ReleaseName(reservation);
            res.error = "failed to write output file";
            res.exitCode = 1;
            stamp();
            return res;
        }
        limiter.Consume(data.size(), cancel);
        if (i == 0 && data.size() > firstSize) firstSize = data.size();
        done += data.size();
        if (estimate == 0 && firstSize > 0)
            estimate = firstSize * (uint64_t)(media.segments.size() + (!media.mapUri.empty() ? 1 : 0));
        if (estimate < done) estimate = done;
        if (opt.onProgress) opt.onProgress(done, estimate);
    }
    file.close();
    if (!file) {
        ReleaseName(reservation);
        res.error = "failed to flush output file";
        res.exitCode = 1;
        stamp();
        return res;
    }

    std::string shaErr;
    std::string sha = Sha256OfFile(fs::path(output).wstring(), shaErr);
    res.ok = true;
    res.size = done;
    res.sha256Hex = sha;
    res.outputPath = output;
    if (opt.onProgress) opt.onProgress(done, done);
    ReleaseName(reservation);
    if (!opt.quiet) {
        PrintLine("[TurboGet] HLS: " + std::to_string(media.segments.size()) + " segments" +
                  (media.key.aes ? ", AES-128" : "") +
                  (media.mapUri.empty() ? "" : ", fMP4"));
    }
    stamp();
    return res;
}

}  // namespace tg
