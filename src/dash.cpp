#include "dash.h"

#include <algorithm>
#include <atomic>
#include <cctype>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <map>
#include <memory>
#include <mutex>
#include <sstream>
#include <string>
#include <vector>

#include "mux.h"
#include "ratelimit.h"
#include "segdl.h"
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

std::string XmlDecode(const std::string& in) {
    std::string out;
    out.reserve(in.size());
    for (size_t i = 0; i < in.size(); ++i) {
        if (in[i] != '&') {
            out += in[i];
            continue;
        }
        size_t semi = in.find(';', i + 1);
        if (semi == std::string::npos) {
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

std::string LocalName(const std::string& tag) {
    size_t colon = tag.rfind(':');
    return colon == std::string::npos ? tag : tag.substr(colon + 1);
}

struct XmlNode {
    std::string name;
    std::map<std::string, std::string> attrs;
    std::vector<std::unique_ptr<XmlNode>> kids;
    std::string text;
};

const XmlNode* Child(const XmlNode* n, const std::string& name) {
    if (!n) return nullptr;
    for (auto& k : n->kids)
        if (k->name == name) return k.get();
    return nullptr;
}

std::string Attr(const XmlNode* n, const std::string& name, const std::string& def = "") {
    if (!n) return def;
    auto it = n->attrs.find(name);
    return it == n->attrs.end() ? def : it->second;
}

std::string BaseUrlOf(const XmlNode* n) {
    const XmlNode* b = Child(n, "BaseURL");
    return b ? b->text : "";
}

bool ParseXml(const std::string& s, XmlNode& root, std::string& err) {
    std::vector<XmlNode*> stack;
    size_t i = 0;
    while (i < s.size()) {
        size_t lt = s.find('<', i);
        if (lt == std::string::npos) break;
        if (lt > i && !stack.empty()) stack.back()->text += s.substr(i, lt - i);
        if (s.compare(lt, 4, "<!--") == 0) {
            size_t e = s.find("-->", lt + 4);
            i = e == std::string::npos ? s.size() : e + 3;
            continue;
        }
        if (s.compare(lt, 9, "<![CDATA[") == 0) {
            size_t e = s.find("]]>", lt + 9);
            if (e != std::string::npos && !stack.empty())
                stack.back()->text += s.substr(lt + 9, e - lt - 9);
            i = e == std::string::npos ? s.size() : e + 3;
            continue;
        }
        if (s.compare(lt, 2, "<?") == 0) {
            size_t e = s.find("?>", lt + 2);
            i = e == std::string::npos ? s.size() : e + 2;
            continue;
        }
        if (s.compare(lt, 2, "<!") == 0) {
            size_t e = s.find('>', lt + 2);
            i = e == std::string::npos ? s.size() : e + 1;
            continue;
        }
        size_t gt = s.find('>', lt + 1);
        if (gt == std::string::npos) {
            err = "malformed XML (unterminated tag)";
            return false;
        }
        bool closing = s[lt + 1] == '/';
        bool selfClose = s[gt - 1] == '/';
        std::string inner =
            s.substr(lt + 1 + (closing ? 1 : 0), gt - lt - 1 - (closing ? 1 : 0) - (selfClose ? 1 : 0));
        if (closing) {
            if (stack.empty()) {
                err = "malformed XML (unexpected closing tag)";
                return false;
            }
            stack.back()->text = Trim(stack.back()->text);
            stack.pop_back();
            i = gt + 1;
            continue;
        }
        XmlNode node;
        size_t p = 0;
        while (p < inner.size() && !isspace((unsigned char)inner[p])) ++p;
        node.name = LocalName(inner.substr(0, p));
        while (p < inner.size()) {
            while (p < inner.size() && isspace((unsigned char)inner[p])) ++p;
            size_t eq = inner.find('=', p);
            if (eq == std::string::npos) break;
            std::string key = Trim(inner.substr(p, eq - p));
            size_t v = eq + 1;
            while (v < inner.size() && isspace((unsigned char)inner[v])) ++v;
            if (v >= inner.size()) break;
            std::string value;
            char quote = inner[v];
            if (quote == '"' || quote == '\'') {
                size_t end = inner.find(quote, v + 1);
                if (end == std::string::npos) break;
                value = inner.substr(v + 1, end - v - 1);
                p = end + 1;
            } else {
                size_t end = inner.find_first_of(" \t\r\n", v);
                value = inner.substr(v, end == std::string::npos ? std::string::npos : end - v);
                p = end == std::string::npos ? inner.size() : end;
            }
            node.attrs[LocalName(key)] = XmlDecode(value);
        }
        std::unique_ptr<XmlNode> owned = std::make_unique<XmlNode>(std::move(node));
        XmlNode* raw = nullptr;
        if (stack.empty()) {
            root = std::move(*owned);
            raw = &root;
        } else {
            stack.back()->kids.push_back(std::move(owned));
            raw = stack.back()->kids.back().get();
        }
        if (!selfClose) stack.push_back(raw);
        i = gt + 1;
    }
    if (!stack.empty()) {
        err = "malformed XML (unclosed elements)";
        return false;
    }
    return true;
}

// ISO 8601 duration such as "PT1H2M3.5S" / "P0DT30S". Returns -1 on error.
double ParseIsoDuration(const std::string& s) {
    if (s.empty() || s[0] != 'P') return -1;
    double total = 0;
    bool inTime = false;
    size_t i = 1;
    while (i < s.size()) {
        if (s[i] == 'T') {
            inTime = true;
            ++i;
            continue;
        }
        char* end = nullptr;
        double v = strtod(s.c_str() + i, &end);
        if (end == s.c_str() + i) {
            ++i;
            continue;
        }
        char unit = *end;
        i = (size_t)(end - s.c_str()) + 1;
        switch (unit) {
            case 'Y': total += v * 365 * 86400; break;
            case 'M': total += inTime ? v * 60 : v * 30 * 86400; break;
            case 'W': total += v * 7 * 86400; break;
            case 'D': total += v * 86400; break;
            case 'H': total += v * 3600; break;
            case 'S': total += v; break;
            default: break;
        }
    }
    return total;
}

bool FetchText(HttpClient& http, const std::string& url, const HeaderList& headers,
               std::string& out, std::atomic<bool>& cancel, std::string& err) {
    out.clear();
    return http.FetchStream(
        util::U82W(url),
        [&](const char* p, size_t n) {
            out.append(p, n);
            return true;
        },
        cancel, err, headers);
}

// ---- SegmentTemplate ------------------------------------------------------

struct TemplateAttrs {
    std::map<std::string, std::string> a;  // lower-case attribute keys
    const XmlNode* timeline = nullptr;
};

void MergeTemplate(const XmlNode* tpl, TemplateAttrs& out) {
    if (!tpl) return;
    for (const auto& kv : tpl->attrs) out.a[Lower(kv.first)] = kv.second;
    if (const XmlNode* tl = Child(tpl, "SegmentTimeline")) out.timeline = tl;
}

std::string GetA(const TemplateAttrs& t, const std::string& key, const std::string& def = "") {
    auto it = t.a.find(key);
    return it == t.a.end() ? def : it->second;
}

std::string FormatNumber(uint64_t v, const std::string& fmt) {
    if (fmt.size() >= 3 && fmt[0] == '0' && fmt.back() == 'd') {
        int width = atoi(fmt.c_str() + 1);
        std::string s = std::to_string(v);
        while ((int)s.size() < width) s.insert(s.begin(), '0');
        return s;
    }
    return std::to_string(v);
}

std::string FillTemplateUrl(const std::string& tpl, const std::string& repId, int bandwidth,
                            bool hasNumber, uint64_t number, bool hasTime, uint64_t time) {
    std::string out;
    size_t i = 0;
    while (i < tpl.size()) {
        if (tpl[i] != '$') {
            out += tpl[i++];
            continue;
        }
        if (i + 1 < tpl.size() && tpl[i + 1] == '$') {
            out += '$';
            i += 2;
            continue;
        }
        size_t end = tpl.find('$', i + 1);
        if (end == std::string::npos) {
            out += tpl.substr(i);
            break;
        }
        std::string token = tpl.substr(i + 1, end - i - 1);
        std::string name = token, fmt;
        size_t pct = token.find('%');
        if (pct != std::string::npos) {
            name = token.substr(0, pct);
            fmt = token.substr(pct + 1);  // "05d" in $Number%05d$
        }
        if (name == "RepresentationID") {
            out += repId;
        } else if (name == "Bandwidth") {
            out += std::to_string(bandwidth);
        } else if (name == "Number" && hasNumber) {
            out += FormatNumber(number, fmt);
        } else if (name == "Time" && hasTime) {
            out += FormatNumber(time, fmt);
        } else {
            out += tpl.substr(i, end - i + 1);
        }
        i = end + 1;
    }
    return out;
}

// ---- Track selection ------------------------------------------------------

struct RepInfo {
    const XmlNode* rep = nullptr;
    const XmlNode* as = nullptr;
    bool video = false;
    bool audio = false;
    int bandwidth = 0;
    std::string id;
    std::string base;
};

bool HasDrm(const XmlNode* rep, const XmlNode* as) {
    if (Child(rep, "ContentProtection")) return true;
    return Child(as, "ContentProtection") != nullptr;
}

std::string RepresentationBase(const std::string& parentBase, const XmlNode* as,
                               const XmlNode* rep) {
    std::string b = util::ResolveUrl(parentBase, BaseUrlOf(as));
    return util::ResolveUrl(b, BaseUrlOf(rep));
}

struct TrackPlan {
    std::string initUrl;
    std::vector<SegmentSpec> segments;
    uint64_t estimate = 0;
    std::string repId;
    int bandwidth = 0;
};

const XmlNode* FindSegmentList(const XmlNode* rep, const XmlNode* as) {
    if (const XmlNode* n = Child(rep, "SegmentList")) return n;
    return Child(as, "SegmentList");
}

bool BuildTrackPlan(const XmlNode* period, const XmlNode* as, const XmlNode* rep,
                    const std::string& base, double periodDuration, TrackPlan& plan,
                    std::string& err) {
    plan.repId = Attr(rep, "id");
    plan.bandwidth = atoi(Attr(rep, "bandwidth", "0").c_str());

    TemplateAttrs tpl;
    if (period) MergeTemplate(Child(period, "SegmentTemplate"), tpl);
    MergeTemplate(Child(as, "SegmentTemplate"), tpl);
    MergeTemplate(Child(rep, "SegmentTemplate"), tpl);

    if (tpl.a.count("media")) {
        const std::string media = tpl.a["media"];
        int timescale = atoi(GetA(tpl, "timescale", "1").c_str());
        if (timescale <= 0) timescale = 1;
        uint64_t startNumber = strtoull(GetA(tpl, "startnumber", "1").c_str(), nullptr, 10);
        if (tpl.a.count("initialization") && !tpl.a["initialization"].empty()) {
            plan.initUrl = util::ResolveUrl(
                base, FillTemplateUrl(tpl.a["initialization"], plan.repId, plan.bandwidth,
                                      false, 0, false, 0));
        }
        std::vector<std::string> urls;
        if (tpl.timeline) {
            uint64_t t = 0;
            uint64_t index = 0;
            for (const auto& sk : tpl.timeline->kids) {
                if (sk->name != "S") continue;
                uint64_t d = strtoull(Attr(sk.get(), "d", "0").c_str(), nullptr, 10);
                if (d == 0) {
                    err = "DASH SegmentTimeline S@d is missing";
                    return false;
                }
                int r = atoi(Attr(sk.get(), "r", "0").c_str());
                std::string tAttr = Attr(sk.get(), "t");
                if (!tAttr.empty()) t = strtoull(tAttr.c_str(), nullptr, 10);
                for (int k = 0; k <= r; ++k) {
                    urls.push_back(util::ResolveUrl(
                        base, FillTemplateUrl(media, plan.repId, plan.bandwidth, true,
                                              startNumber + index, true, t)));
                    t += d;
                    ++index;
                    if (urls.size() > 100000) {
                        err = "too many DASH segments";
                        return false;
                    }
                }
            }
            if (urls.empty()) {
                err = "DASH SegmentTimeline has no segments";
                return false;
            }
        } else {
            std::string durAttr = GetA(tpl, "duration");
            if (durAttr.empty() || periodDuration <= 0) {
                err = "DASH SegmentTemplate needs SegmentTimeline or duration plus a Period "
                      "duration";
                return false;
            }
            double segDuration = atof(durAttr.c_str());
            if (segDuration <= 0) {
                err = "invalid DASH segment duration";
                return false;
            }
            double count = std::ceil(periodDuration * timescale / segDuration);
            if (count < 1 || count > 100000) {
                err = "unreasonable DASH segment count";
                return false;
            }
            for (size_t i = 0; i < (size_t)count; ++i) {
                urls.push_back(util::ResolveUrl(
                    base, FillTemplateUrl(media, plan.repId, plan.bandwidth, true,
                                          startNumber + i, false, 0)));
            }
        }
        for (auto& u : urls) {
            SegmentSpec s;
            s.url = std::move(u);
            plan.segments.push_back(std::move(s));
        }
    } else if (const XmlNode* list = FindSegmentList(rep, as)) {
        if (const XmlNode* init = Child(list, "Initialization")) {
            std::string src = Attr(init, "sourceURL");
            if (!src.empty()) plan.initUrl = util::ResolveUrl(base, src);
        }
        for (const auto& k : list->kids) {
            if (k->name != "SegmentURL") continue;
            std::string m = Attr(k.get(), "media");
            if (m.empty()) continue;
            SegmentSpec s;
            s.url = util::ResolveUrl(base, m);
            std::string range = Attr(k.get(), "mediaRange");
            if (!range.empty()) {
                size_t dash = range.find('-');
                if (dash != std::string::npos) {
                    uint64_t a = strtoull(range.c_str(), nullptr, 10);
                    uint64_t b = strtoull(range.c_str() + dash + 1, nullptr, 10);
                    if (b > a) {
                        s.hasRange = true;
                        s.offset = a;
                        s.length = b - a + 1;
                    }
                }
            }
            plan.segments.push_back(std::move(s));
        }
        if (plan.segments.empty()) {
            err = "DASH SegmentList has no SegmentURL entries";
            return false;
        }
    } else {
        err = "DASH SegmentBase/on-demand manifests are not supported yet";
        return false;
    }

    if (plan.bandwidth > 0 && periodDuration > 0)
        plan.estimate = (uint64_t)((double)plan.bandwidth / 8.0 * periodDuration);
    return true;
}

std::string SidecarFingerprint(const std::string& url, const TrackPlan& plan) {
    return "dash v1\n" + url + "\n" + plan.repId + "\n" +
           std::to_string(plan.segments.size()) + "\n" + (plan.initUrl.empty() ? "0" : "1");
}

}  // namespace

bool LooksLikeDashUrl(const std::wstring& url) {
    std::string u = Lower(util::W2U8(url));
    size_t cut = u.find_first_of("?#");
    if (cut != std::string::npos) u.resize(cut);
    return u.size() >= 4 && u.rfind(".mpd") == u.size() - 4;
}

DownloadResult DownloadDash(HttpClient& http, const DownloadOptions& opt,
                            std::atomic<bool>& cancel) {
    DownloadResult res;
    const auto t0 = std::chrono::steady_clock::now();
    auto stamp = [&]() {
        res.seconds = std::chrono::duration<double>(std::chrono::steady_clock::now() - t0).count();
    };
    std::string url = opt.urlUtf8.empty() ? util::W2U8(opt.url) : opt.urlUtf8;
    if (url.rfind("http", 0) != 0) {
        res.error = "invalid DASH URL";
        res.exitCode = 1;
        return res;
    }

    std::string manifest, err;
    if (!FetchText(http, url, opt.extraHeaders, manifest, cancel, err)) {
        res.error = "cannot fetch DASH manifest: " + err;
        res.exitCode = 6;
        stamp();
        return res;
    }

    XmlNode root;
    if (!ParseXml(manifest, root, err)) {
        res.error = "cannot parse DASH manifest: " + err;
        res.exitCode = 6;
        stamp();
        return res;
    }
    if (root.name != "MPD") {
        res.error = "not a DASH manifest (root element is not MPD)";
        res.exitCode = 6;
        stamp();
        return res;
    }
    if (Lower(Attr(&root, "type", "static")) == "dynamic") {
        res.error = "live DASH manifests are not supported";
        res.exitCode = 6;
        stamp();
        return res;
    }

    std::vector<const XmlNode*> periods;
    for (const auto& k : root.kids)
        if (k->name == "Period") periods.push_back(k.get());
    if (periods.empty()) {
        res.error = "DASH manifest has no Period";
        res.exitCode = 6;
        stamp();
        return res;
    }
    if (periods.size() > 1) {
        res.error = "multi-period DASH is not supported yet";
        res.exitCode = 6;
        stamp();
        return res;
    }
    const XmlNode* period = periods[0];

    double periodDuration = ParseIsoDuration(Attr(period, "duration"));
    if (periodDuration < 0) periodDuration = ParseIsoDuration(Attr(&root, "mediaPresentationDuration"));

    std::string base = util::ResolveUrl(url, BaseUrlOf(&root));
    base = util::ResolveUrl(base, BaseUrlOf(period));

    std::vector<RepInfo> reps;
    for (const auto& asOwned : period->kids) {
        const XmlNode* as = asOwned.get();
        if (as->name != "AdaptationSet") continue;
        std::string ct = Lower(Attr(as, "contentType"));
        std::string mime = Lower(Attr(as, "mimeType"));
        bool video = ct.find("video") != std::string::npos ||
                     (ct.empty() && mime.rfind("video/", 0) == 0);
        bool audio = ct.find("audio") != std::string::npos ||
                     (ct.empty() && mime.rfind("audio/", 0) == 0);
        if (!video && !audio) continue;
        for (const auto& repOwned : as->kids) {
            const XmlNode* rep = repOwned.get();
            if (rep->name != "Representation") continue;
            if (HasDrm(rep, as)) {
                res.error = "DRM-protected DASH is not supported";
                res.exitCode = 6;
                stamp();
                return res;
            }
            RepInfo r;
            r.rep = rep;
            r.as = as;
            r.video = video;
            r.audio = audio;
            r.bandwidth = atoi(Attr(rep, "bandwidth", "0").c_str());
            r.id = Attr(rep, "id");
            r.base = RepresentationBase(base, as, rep);
            reps.push_back(std::move(r));
        }
    }

    const RepInfo* videoRep = nullptr;
    const RepInfo* audioRep = nullptr;
    for (const auto& r : reps) {
        if (r.video && (!videoRep || r.bandwidth > videoRep->bandwidth)) videoRep = &r;
        if (r.audio && (!audioRep || r.bandwidth > audioRep->bandwidth)) audioRep = &r;
    }
    if (!videoRep && !audioRep) {
        res.error = "DASH manifest has no audio/video representations";
        res.exitCode = 6;
        stamp();
        return res;
    }

    const bool both = videoRep && audioRep;
    const std::wstring defaultExt = videoRep ? L".mp4" : L".m4a";
    std::wstring output, reservation;
    int exitCode = 0;
    if (!ResolveMediaOutput(opt, defaultExt, output, reservation, exitCode, err)) {
        res.error = err;
        res.exitCode = exitCode;
        stamp();
        return res;
    }
    res.outputPath = output;
    if (opt.onOutput) opt.onOutput(output);

    std::wstring videoTmp = output + L".video.mp4";
    std::wstring audioTmp = output + L".audio.m4a";
    std::error_code ec;
    if (opt.force) {
        fs::remove(videoTmp, ec);
        fs::remove(audioTmp, ec);
    }

    std::atomic<uint64_t> vDone(0), aDone(0), vTotal(0), aTotal(0);
    auto combinedProgress = [&](bool video) {
        return [&, video](uint64_t done, uint64_t total) {
            if (video) {
                vDone.store(done);
                if (total) vTotal.store(total);
            } else {
                aDone.store(done);
                if (total) aTotal.store(total);
            }
            if (opt.onProgress) opt.onProgress(vDone.load() + aDone.load(),
                                               vTotal.load() + aTotal.load());
        };
    };

    RateLimiter limiter(opt.limitBytesPerSec);
    auto downloadTrack = [&](const RepInfo* info, const std::wstring& target,
                             bool video) -> bool {
        TrackPlan plan;
        if (!BuildTrackPlan(period, info->as, info->rep, info->base, periodDuration, plan, err)) {
            res.error = err;
            res.exitCode = 6;
            return false;
        }
        if (!opt.force && fs::exists(target, ec) && !ec) {
            uint64_t sz = (uint64_t)fs::file_size(target, ec);
            if (!ec && sz > 0) {
                if (video) {
                    vDone.store(sz);
                    vTotal.store(sz);
                } else {
                    aDone.store(sz);
                    aTotal.store(sz);
                }
                return true;
            }
        }
        SegmentSetOptions set;
        set.finalPath = target;
        set.concurrency = std::max(1, std::min(16, opt.threads));
        set.retries = opt.retries;
        set.fingerprint = SidecarFingerprint(url, plan);
        set.segments = std::move(plan.segments);
        set.estimate = plan.estimate;
        if (!plan.initUrl.empty()) set.init.url = plan.initUrl;

        DownloadOptions o = opt;
        o.onProgress = combinedProgress(video);
        auto trackFetch = [&](const SegmentSpec& spec, std::vector<unsigned char>& data,
                              std::string& ferr) -> bool {
            data.clear();
            auto sink = [&](const char* p, size_t n) {
                data.insert(data.end(), (const unsigned char*)p, (const unsigned char*)p + n);
                limiter.Consume(n, cancel);
                return !cancel.load();
            };
            return http.FetchStream(util::U82W(spec.url), sink, cancel, ferr,
                                    opt.extraHeaders);
        };
        SegmentSetResult sr;
        if (!DownloadSegmentSet(http, o, set, cancel, trackFetch, sr)) {
            res.error = sr.error;
            res.cancelled = sr.cancelled;
            res.exitCode = sr.cancelled ? 130 : 6;
            return false;
        }
        if (!opt.quiet) {
            PrintLine(std::string("[TurboGet] DASH ") + (video ? "video" : "audio") + ": " +
                      std::to_string(sr.totalSegments) + " segments" +
                      (sr.resumedSegments
                           ? ", resumed " + std::to_string(sr.resumedSegments)
                           : ""));
        }
        return true;
    };

    if (videoRep && !downloadTrack(videoRep, both ? videoTmp : output, true)) {
        ReleaseMediaOutput(reservation);
        stamp();
        return res;
    }
    if (audioRep && !downloadTrack(audioRep, both ? audioTmp : output, false)) {
        ReleaseMediaOutput(reservation);
        stamp();
        return res;
    }

    if (both) {
        std::wstring muxErr;
        bool muxed = false;
        if (!FindFfmpeg().empty()) {
            muxed = MuxAv(videoTmp, audioTmp, output, muxErr, &cancel);
        }
        if (cancel.load()) {
            ReleaseMediaOutput(reservation);
            res.cancelled = true;
            res.exitCode = 130;
            res.error = "interrupted; downloaded tracks are kept, run again to resume";
            stamp();
            return res;
        }
        if (!muxed) {
            // Keep the video as the result and preserve the audio next to it.
            fs::path outPath(output);
            fs::path audioOut = outPath.parent_path() /
                                (outPath.stem().wstring() + L".audio.m4a");
            fs::remove(output, ec);
            fs::rename(videoTmp, output, ec);
            if (ec) {
                ReleaseMediaOutput(reservation);
                res.error = "cannot finalize DASH video file";
                stamp();
                return res;
            }
            std::error_code ec2;
            fs::remove(audioOut, ec2);
            fs::rename(audioTmp, audioOut, ec2);
            res.note = FindFfmpeg().empty()
                           ? "ffmpeg not found: saved video only; audio kept as " +
                                 util::W2U8(audioOut.wstring())
                           : "ffmpeg mux failed: saved video only; audio kept as " +
                                 util::W2U8(audioOut.wstring());
        } else {
            fs::remove(videoTmp, ec);
            fs::remove(audioTmp, ec);
        }
    }

    std::string shaErr;
    std::string sha = Sha256OfFile(fs::path(output).wstring(), shaErr);
    std::error_code szEc;
    uint64_t size = (uint64_t)fs::file_size(fs::path(output), szEc);
    ReleaseMediaOutput(reservation);
    res.ok = true;
    res.size = szEc ? 0 : size;
    res.sha256Hex = sha;
    res.outputPath = output;
    if (!opt.quiet) {
        PrintLine("[TurboGet] DASH: " + std::string(videoRep ? "video" : "") +
                  (videoRep && audioRep ? " + audio" : "") + " -> " +
                  util::W2U8(fs::path(output).filename().wstring()));
    }
    stamp();
    return res;
}

}  // namespace tg
