using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace Lensing.App;

// DASH (.mpd) 支持：SegmentTemplate（duration 换算 / SegmentTimeline）+ SegmentList + BaseURL；
// 选最高带宽的视频/音频 Representations；分片并发下载、断点续传（<target>.lensing-dash）；有 ffmpeg 则合并，
// 没有或合并失败时保留视频并把音频另存 <stem>.audio.m4a（与 C++ CLI 的行为一致）。
public sealed partial class DownloadEngine
{
    private sealed class DashSegment
    {
        public string Url = "";
        public long Offset = -1;
        public long Length;
        public bool HasRange => Offset >= 0 && Length > 0;
    }

    private sealed class DashTrack
    {
        public string RepId = "";
        public long Bandwidth;
        public DashSegment? Init;
        public List<DashSegment> Segments = new();
        public double Duration;
    }

    private static string Attr(XElement? e, string name) =>
        e?.Attribute(name)?.Value ?? "";

    private static string LocalName(XElement e) => e.Name.LocalName;

    private static XElement? ChildEl(XElement? e, string name)
    {
        if (e == null) return null;
        foreach (var c in e.Elements())
            if (LocalName(c) == name) return c;
        return null;
    }

    private static IEnumerable<XElement> ChildEls(XElement e, string name)
    {
        foreach (var c in e.Elements())
            if (LocalName(c) == name) yield return c;
    }

    private static string BaseUrlOf(XElement? e)
    {
        var b = ChildEl(e, "BaseURL");
        return b != null ? b.Value.Trim() : "";
    }

    private static string ResolveDashUrl(string baseUrl, string rel)
    {
        rel = (rel ?? "").Trim();
        if (rel.Length == 0) return baseUrl;
        if (Uri.TryCreate(rel, UriKind.Absolute, out var abs) &&
            (abs.Scheme == Uri.UriSchemeHttp || abs.Scheme == Uri.UriSchemeHttps))
            return abs.ToString();
        if (Uri.TryCreate(baseUrl, UriKind.Absolute, out var b) &&
            Uri.TryCreate(b, rel, out var joined))
            return joined.ToString();
        return rel;
    }

    private static double ParseIsoDuration(string s)
    {
        if (string.IsNullOrEmpty(s) || s[0] != 'P') return -1;
        double total = 0;
        bool inTime = false;
        int i = 1;
        while (i < s.Length)
        {
            if (s[i] == 'T') { inTime = true; i++; continue; }
            int start = i;
            while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.')) i++;
            if (i == start)
            {
                if (i + 1 < s.Length && char.IsLetter(s[i]) && char.IsLetter(s[i + 1]) && i + 1 == start + 1)
                {
                    // malformed segment like "MS" — skip one char
                }
                i++;
                continue;
            }
            if (!double.TryParse(s.AsSpan(start, i - start), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out double v))
            {
                i++;
                continue;
            }
            char unit = i < s.Length ? s[i] : '\0';
            if (i < s.Length) i++;
            switch (unit)
            {
                case 'Y': total += v * 365 * 86400; break;
                case 'M': total += inTime ? v * 60 : v * 30 * 86400; break;
                case 'W': total += v * 7 * 86400; break;
                case 'D': total += v * 86400; break;
                case 'H': total += v * 3600; break;
                case 'S': total += v; break;
            }
        }
        return total;
    }

    private static string FormatDashNumber(ulong v, string fmt)
    {
        if (fmt.Length >= 2 && fmt[0] == '0' && fmt.EndsWith("d", StringComparison.Ordinal))
        {
            int width = 0;
            if (int.TryParse(fmt.AsSpan(1, fmt.Length - 2), out int w)) width = w;
            string s = v.ToString(CultureInfo.InvariantCulture);
            if (width > 0 && s.Length < width) s = s.PadLeft(width, '0');
            return s;
        }
        return v.ToString(CultureInfo.InvariantCulture);
    }

    private static string FillDashTemplate(string tpl, string repId, long bandwidth,
        bool hasNumber, ulong number, bool hasTime, ulong time)
    {
        var sb = new StringBuilder();
        int i = 0;
        while (i < tpl.Length)
        {
            if (tpl[i] != '$') { sb.Append(tpl[i++]); continue; }
            if (i + 1 < tpl.Length && tpl[i + 1] == '$') { sb.Append('$'); i += 2; continue; }
            int end = tpl.IndexOf('$', i + 1);
            if (end < 0) { sb.Append(tpl.Substring(i)); break; }
            string token = tpl.Substring(i + 1, end - i - 1);
            string name = token, fmt = "";
            int pct = token.IndexOf('%');
            if (pct >= 0) { name = token.Substring(0, pct); fmt = token.Substring(pct + 1); }
            if (name == "RepresentationID") sb.Append(repId);
            else if (name == "Bandwidth") sb.Append(bandwidth.ToString(CultureInfo.InvariantCulture));
            else if (name == "Number" && hasNumber) sb.Append(FormatDashNumber(number, fmt));
            else if (name == "Time" && hasTime) sb.Append(FormatDashNumber(time, fmt));
            else sb.Append(tpl.AsSpan(i, end - i + 1));
            i = end + 1;
        }
        return sb.ToString();
    }

    private sealed class DashTemplate
    {
        public Dictionary<string, string> Attrs = new(StringComparer.OrdinalIgnoreCase);
        public XElement? Timeline;

        public void Merge(XElement? tpl)
        {
            if (tpl == null) return;
            foreach (var a in tpl.Attributes())
                Attrs[a.Name.LocalName.ToLowerInvariant()] = a.Value;
            var tl = ChildEl(tpl, "SegmentTimeline");
            if (tl != null) Timeline = tl;
        }

        public string Get(string key, string def = "") =>
            Attrs.TryGetValue(key.ToLowerInvariant(), out var v) ? v : def;
    }

    private static bool TryParseDashRange(string range, out long start, out long length)
    {
        start = 0; length = 0;
        if (string.IsNullOrWhiteSpace(range)) return false;
        string s = range.Trim();
        int dash = s.IndexOf('-');
        if (dash <= 0 || dash >= s.Length - 1) return false;
        if (!long.TryParse(s.AsSpan(0, dash), NumberStyles.Integer, CultureInfo.InvariantCulture, out long a) ||
            !long.TryParse(s.AsSpan(dash + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out long b))
            return false;
        if (a < 0 || b < a) return false;
        long diff = b - a;
        if (diff == long.MaxValue) return false;
        start = a;
        length = diff + 1;
        return true;
    }

    private static ushort ReadBe16(byte[] b, int o) => (ushort)((b[o] << 8) | b[o + 1]);
    private static uint ReadBe32(byte[] b, int o) =>
        ((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | b[o + 3];
    private static ulong ReadBe64(byte[] b, int o) => ((ulong)ReadBe32(b, o) << 32) | ReadBe32(b, o + 4);

    /// <summary>解析 SegmentBase 的 sidx box：从 indexRange 响应按引用大小展开出各分片的字节区间。</summary>
    private static bool ParseDashSidx(byte[] data, long sidxStart, string mediaUrl,
        List<DashSegment> output, out string error)
    {
        error = "";
        if (data.Length < 32 || data[4] != 's' || data[5] != 'i' || data[6] != 'd' || data[7] != 'x')
        {
            error = "DASH indexRange response is not a valid sidx box";
            return false;
        }
        ulong boxSize = ReadBe32(data, 0);
        int headerSize = 8;
        if (boxSize == 1)
        {
            if (data.Length < 16) { error = "sidx header truncated"; return false; }
            boxSize = ReadBe64(data, 8);
            headerSize = 16;
        }
        else if (boxSize == 0)
        {
            boxSize = (ulong)data.Length;
        }
        if (boxSize < 32 || headerSize + 28 > data.Length)
        {
            error = "sidx box size invalid or truncated";
            return false;
        }
        byte version = data[headerSize];
        if (version > 1) { error = "unsupported sidx version"; return false; }
        int p = headerSize + 4 + 4 + 4; // version/flags + reference_ID + timescale
        ulong firstOffset;
        if (version == 1)
        {
            firstOffset = ReadBe64(data, p + 8);
            p += 16;
        }
        else
        {
            firstOffset = ReadBe32(data, p + 4);
            p += 8;
        }
        if (p + 4 > data.Length) { error = "sidx reference_count truncated"; return false; }
        int refCount = ReadBe16(data, p + 2);
        p += 4;
        if (refCount <= 0 || refCount > 100000 ||
            (long)p + (long)refCount * 12 > data.Length || (long)p + (long)refCount * 12 > (long)boxSize)
        {
            error = "sidx reference_count invalid or truncated";
            return false;
        }
        long cur = sidxStart + (long)boxSize + (long)firstOffset;
        if (cur < 0) { error = "sidx first offset out of range"; return false; }
        for (int i = 0; i < refCount; i++)
        {
            uint info = ReadBe32(data, p);
            uint size = info & 0x7FFFFFFF;
            p += 12;
            if ((info & 0x80000000u) != 0)
            {
                error = "nested DASH sidx references are not supported";
                return false;
            }
            if (size == 0) { error = "sidx segment has zero referenced_size"; return false; }
            output.Add(new DashSegment { Url = mediaUrl, Offset = cur, Length = size });
            cur += size;
        }
        return output.Count > 0;
    }

    /// <summary>解析单个 Representation 的初始化分片与媒体分片列表。成功返回 null，失败返回错误说明。</summary>
    private static async Task<string?> BuildDashTrackAsync(HttpClient client, DownloadOptions o,
        XElement period, XElement aset, XElement rep,
        string baseUrl, double periodDuration, DashTrack plan, CancellationToken ct)
    {
        plan.RepId = Attr(rep, "id");
        long.TryParse(Attr(rep, "bandwidth"), NumberStyles.Integer, CultureInfo.InvariantCulture, out plan.Bandwidth);

        var tpl = new DashTemplate();
        tpl.Merge(ChildEl(period, "SegmentTemplate"));
        tpl.Merge(ChildEl(aset, "SegmentTemplate"));
        tpl.Merge(ChildEl(rep, "SegmentTemplate"));

        if (tpl.Attrs.ContainsKey("media"))
        {
            string media = tpl.Get("media");
            long.TryParse(tpl.Get("timescale", "1"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long timescale);
            if (timescale <= 0) timescale = 1;
            ulong startNumber = 1;
            if (ulong.TryParse(tpl.Get("startnumber", "1"), NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong sn))
                startNumber = sn;
            ulong.TryParse(tpl.Get("presentationtimeoffset", "0"), NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong pto);

            string initTpl = tpl.Get("initialization");
            if (initTpl.Length > 0)
            {
                plan.Init = new DashSegment
                {
                    Url = ResolveDashUrl(baseUrl, FillDashTemplate(initTpl, plan.RepId, plan.Bandwidth,
                        true, startNumber, false, 0))
                };
            }

            var urls = new List<string>();
            if (tpl.Timeline != null)
            {
                var parsed = new List<(bool HasT, ulong T, ulong D, long R)>();
                foreach (var sk in ChildEls(tpl.Timeline, "S"))
                {
                    if (!ulong.TryParse(Attr(sk, "d"), NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong d) || d == 0)
                        return "DASH SegmentTimeline S@d is missing or invalid";
                    long.TryParse(Attr(sk, "r"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long r);
                    string tAttr = Attr(sk, "t");
                    bool hasT = tAttr.Length > 0;
                    ulong tVal = 0;
                    if (hasT && !ulong.TryParse(tAttr, NumberStyles.Integer, CultureInfo.InvariantCulture, out tVal))
                        return "DASH SegmentTimeline S@t is invalid";
                    parsed.Add((hasT, tVal, d, r));
                }

                ulong t = 0, index = 0;
                for (int si = 0; si < parsed.Count; si++)
                {
                    var (hasT, tVal, d, r) = parsed[si];
                    if (hasT) t = tVal;

                    if (r < 0)
                    {
                        // r="-1"：重复到下一个带显式 t 的 <S> 起点，最后一个 <S> 则到 Period/MPD 时长末尾。
                        bool hasEnd = false;
                        ulong endBoundary = 0;
                        for (int j = si + 1; j < parsed.Count; j++)
                        {
                            if (parsed[j].HasT) { endBoundary = parsed[j].T; hasEnd = true; break; }
                        }
                        if (!hasEnd)
                        {
                            if (periodDuration <= 0)
                                return "DASH SegmentTimeline r=\"-1\" requires next S@t or Period/MPD duration";
                            endBoundary = (ulong)Math.Round(periodDuration * timescale);
                        }
                        ulong count = 0;
                        if (endBoundary > t)
                        {
                            ulong diff = endBoundary - t;
                            count = diff / d + (diff % d == 0 ? 0UL : 1UL);
                        }
                        for (ulong k = 0; k < count; k++)
                        {
                            urls.Add(ResolveDashUrl(baseUrl, FillDashTemplate(media, plan.RepId, plan.Bandwidth,
                                true, startNumber + index, true, t)));
                            t += d;
                            index++;
                            if (urls.Count > 100000) return "too many DASH segments";
                        }
                    }
                    else
                    {
                        for (long k = 0; k <= r && urls.Count <= 100000; k++)
                        {
                            urls.Add(ResolveDashUrl(baseUrl, FillDashTemplate(media, plan.RepId, plan.Bandwidth,
                                true, startNumber + index, true, t)));
                            t += d;
                            index++;
                        }
                        if (urls.Count > 100000) return "too many DASH segments";
                    }
                }
                if (urls.Count == 0) return "DASH SegmentTimeline has no segments";
            }
            else
            {
                string durAttr = tpl.Get("duration");
                if (durAttr.Length == 0 || periodDuration <= 0)
                    return "DASH SegmentTemplate needs SegmentTimeline or duration plus a Period duration";
                if (!double.TryParse(durAttr, NumberStyles.Float, CultureInfo.InvariantCulture, out double segDuration) ||
                    segDuration <= 0)
                    return "invalid DASH segment duration";

                bool isIntDur = ulong.TryParse(durAttr, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong durTicks) && durTicks > 0;
                double countD;
                if (isIntDur)
                {
                    ulong totalTicks = (ulong)Math.Round(periodDuration * timescale);
                    countD = totalTicks == 0 ? 0 : (totalTicks - 1) / durTicks + 1;
                }
                else
                {
                    countD = Math.Ceiling(periodDuration * timescale / segDuration - 1e-6);
                }
                if (countD < 1 || countD > 100000) return "unreasonable DASH segment count";
                int count = (int)countD;
                for (int i = 0; i < count; i++)
                {
                    ulong timeVal = isIntDur
                        ? (ulong)((long)pto + (long)i * (long)durTicks)
                        : (ulong)Math.Round(pto + i * segDuration);
                    urls.Add(ResolveDashUrl(baseUrl, FillDashTemplate(media, plan.RepId, plan.Bandwidth,
                        true, startNumber + (ulong)i, true, timeVal)));
                }
            }
            foreach (var u in urls) plan.Segments.Add(new DashSegment { Url = u });
            plan.Duration = periodDuration;
            return null;
        }

        XElement? list = ChildEl(rep, "SegmentList") ?? ChildEl(aset, "SegmentList") ?? ChildEl(period, "SegmentList");
        if (list != null)
        {
            var init = ChildEl(list, "Initialization");
            if (init != null)
            {
                string src = Attr(init, "sourceURL");
                string initUrl = src.Length > 0 ? ResolveDashUrl(baseUrl, src) : baseUrl;
                var initSeg = new DashSegment { Url = initUrl };
                string rAttr = Attr(init, "range");
                if (rAttr.Length > 0)
                {
                    if (!TryParseDashRange(rAttr, out long o0, out long l0))
                        return "invalid DASH Initialization@range";
                    initSeg.Offset = o0;
                    initSeg.Length = l0;
                }
                plan.Init = initSeg;
            }
            foreach (var k in ChildEls(list, "SegmentURL"))
            {
                string m = Attr(k, "media");
                if (m.Length == 0) continue;
                var seg = new DashSegment { Url = ResolveDashUrl(baseUrl, m) };
                string range = Attr(k, "mediaRange");
                if (range.Length > 0)
                {
                    if (!TryParseDashRange(range, out long a, out long len))
                        return "invalid DASH mediaRange";
                    seg.Offset = a;
                    seg.Length = len;
                }
                plan.Segments.Add(seg);
            }
            if (plan.Segments.Count == 0) return "DASH SegmentList has no SegmentURL entries";
            plan.Duration = periodDuration;
            return null;
        }

        XElement? segBase = ChildEl(rep, "SegmentBase") ?? ChildEl(aset, "SegmentBase") ?? ChildEl(period, "SegmentBase");
        if (segBase == null)
            return "DASH Representation has no SegmentTemplate media, SegmentList or SegmentBase";

        string indexRange = Attr(segBase, "indexRange");
        if (!TryParseDashRange(indexRange, out long sStart, out long sLen))
            return "DASH SegmentBase requires a valid indexRange";
        if (sLen <= 0 || sLen > 4 * 1024 * 1024)
            return "DASH SegmentBase indexRange size is unreasonable";

        byte[] sidx;
        try
        {
            sidx = await FetchDashSmallRangeAsync(client, o,
                new DashSegment { Url = baseUrl, Offset = sStart, Length = sLen }, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return "DASH indexRange fetch failed: " + DescribeRequestError(ex); }

        if (!ParseDashSidx(sidx, sStart, baseUrl, plan.Segments, out string serr)) return serr;

        var initBase = ChildEl(segBase, "Initialization");
        if (initBase != null)
        {
            string src = Attr(initBase, "sourceURL");
            string initUrl = src.Length > 0 ? ResolveDashUrl(baseUrl, src) : baseUrl;
            var initSeg = new DashSegment { Url = initUrl };
            string rAttr = Attr(initBase, "range");
            if (rAttr.Length > 0)
            {
                if (!TryParseDashRange(rAttr, out long o0, out long l0))
                    return "invalid DASH SegmentBase Initialization@range";
                initSeg.Offset = o0;
                initSeg.Length = l0;
            }
            plan.Init = initSeg;
        }
        plan.Duration = periodDuration;
        return null;
    }

    /// <summary>分片清单指纹：只取 URL 路径与 Range（不含签名 query），分段范围变化才使缓存失效。</summary>
    private static string DashFingerprint(DashTrack plan)
    {
        static string PathOf(string url) =>
            url.Length > 0 && Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.AbsolutePath : url;
        var sb = new StringBuilder();
        sb.Append(plan.RepId).Append('|')
          .Append(plan.Init != null ? PathOf(plan.Init.Url) : "").Append('|')
          .Append(plan.Init?.Offset ?? -1).Append('|').Append(plan.Init?.Length ?? 0).Append('\n');
        foreach (var s in plan.Segments)
            sb.Append(PathOf(s.Url)).Append('|').Append(s.Offset).Append('|').Append(s.Length).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private async Task<DownloadResult> DownloadDashAsync(DownloadOptions o, string dir,
        IProgress<DownloadProgress>? progress, CancellationToken ct, Stopwatch sw)
    {
        using var client = CreateClient(o, Math.Clamp(o.Threads, DownloadLimits.MinThreads, DownloadLimits.MaxThreads) + 2);
        DownloadResult DashFail(string msg) => Fail(msg, sw.Elapsed.TotalSeconds, 6);

        string manifest;
        try
        {
            (manifest, _) = await FetchTextAsync(client, o, o.Url, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return DashFail("cannot fetch DASH manifest: " + DescribeRequestError(ex));
        }

        XDocument doc;
        try { doc = XDocument.Parse(manifest); }
        catch (Exception ex) { return DashFail("cannot parse DASH manifest: " + ex.Message); }
        var root = doc.Root;
        if (root == null || LocalName(root) != "MPD") return DashFail("not a DASH manifest (root element is not MPD)");
        if (Attr(root, "type").ToLowerInvariant() == "dynamic") return DashFail("live DASH manifests are not supported");

        var periods = ChildEls(root, "Period").ToList();
        if (periods.Count == 0) return DashFail("DASH manifest has no Period");
        if (periods.Count > 1) return DashFail("multi-period DASH is not supported yet");
        var period = periods[0];

        double periodDuration = ParseIsoDuration(Attr(period, "duration"));
        if (periodDuration < 0) periodDuration = ParseIsoDuration(Attr(root, "mediaPresentationDuration"));

        string baseRoot = ResolveDashUrl(o.Url, BaseUrlOf(root));
        string basePeriod = ResolveDashUrl(baseRoot, BaseUrlOf(period));

        XElement? videoRep = null, audioRep = null, videoAs = null, audioAs = null;
        string videoBase = "", audioBase = "";
        long videoBw = -1, audioBw = -1;

        foreach (var aset in ChildEls(period, "AdaptationSet"))
        {
            string ctype = Attr(aset, "contentType").ToLowerInvariant();
            string mime = Attr(aset, "mimeType").ToLowerInvariant();
            bool video = ctype.Contains("video") || (ctype.Length == 0 && mime.StartsWith("video/"));
            bool audio = ctype.Contains("audio") || (ctype.Length == 0 && mime.StartsWith("audio/"));
            if (!video && !audio) continue;
            string asBase = ResolveDashUrl(basePeriod, BaseUrlOf(aset));
            foreach (var rep in ChildEls(aset, "Representation"))
            {
                if (ChildEl(rep, "ContentProtection") != null || ChildEl(aset, "ContentProtection") != null)
                    return DashFail("DRM-protected DASH is not supported");
                long.TryParse(Attr(rep, "bandwidth"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long bw);
                string repBase = ResolveDashUrl(asBase, BaseUrlOf(rep));
                if (video && bw > videoBw)
                {
                    videoRep = rep; videoAs = aset; videoBw = bw; videoBase = repBase;
                }
                if (audio && bw > audioBw)
                {
                    audioRep = rep; audioAs = aset; audioBw = bw; audioBase = repBase;
                }
            }
        }
        if (videoRep == null && audioRep == null)
            return DashFail("DASH manifest has no audio/video representations");

        bool both = videoRep != null && audioRep != null;
        string defaultExt = videoRep != null ? ".mp4" : ".m4a";
        string candidate;
        if (!string.IsNullOrWhiteSpace(o.OutputPath))
        {
            string requested = o.OutputPath.Trim();
            string full = Path.IsPathRooted(requested) ? requested : Path.Combine(dir, requested);
            string parent = Path.GetDirectoryName(full) ?? dir;
            if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
            string name = CleanFileName(Path.GetFileName(full));
            if (name.Length == 0) name = "download";
            if (Path.GetExtension(name).Length == 0) name += defaultExt;
            candidate = Path.Combine(parent, name);
        }
        else
        {
            string name = CleanFileName(Fmt.GuessName(o.Url));
            if (name.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - 4);
            if (name.Length == 0) name = "dash";
            candidate = Path.Combine(dir, name + defaultExt);
        }

        // 与 HTTP/HLS 一致走输出名预留：并发同名任务不会互相覆盖 .video.mp4 / .audio.m4a / sidecar。
        string output = ReserveOutput(candidate, o, ".lensing-dash");
        string videoTmp = output + ".video.mp4";
        string audioTmp = output + ".audio.m4a";

        try
        {
            DashTrack? videoPlan = null, audioPlan = null;
            try
            {
                if (videoRep != null)
                {
                    videoPlan = new DashTrack();
                    string? perr = await BuildDashTrackAsync(client, o, period, videoAs!, videoRep,
                        videoBase, periodDuration, videoPlan, ct);
                    if (perr != null) return Fail(perr, sw.Elapsed.TotalSeconds, 6);
                }
                if (audioRep != null)
                {
                    audioPlan = new DashTrack();
                    string? perr = await BuildDashTrackAsync(client, o, period, audioAs!, audioRep,
                        audioBase, periodDuration, audioPlan, ct);
                    if (perr != null) return Fail(perr, sw.Elapsed.TotalSeconds, 6);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { return DashFail("DASH manifest parse failed: " + DescribeRequestError(ex)); }

            static int UnitsOf(DashTrack p) => p.Segments.Count + (p.Init != null ? 1 : 0);
            int totalUnits = (videoPlan != null ? UnitsOf(videoPlan) : 0) + (audioPlan != null ? UnitsOf(audioPlan) : 0);
            long progressBytes = 0, segDoneBytes = 0;
            int completedUnits = 0;

            long EstimateTotal()
            {
                int cu = Interlocked.CompareExchange(ref completedUnits, 0, 0);
                if (cu <= 0 || totalUnits <= 0) return 0;
                double avg = Interlocked.Read(ref segDoneBytes) / (double)cu;
                return avg >= 0 ? (long)Math.Min(long.MaxValue, avg * totalUnits) : 0;
            }

            using var pump = new ProgressPump(progress, () => Interlocked.Read(ref progressBytes), EstimateTotal,
                () => totalUnits > 0 ? (double)Interlocked.CompareExchange(ref completedUnits, 0, 0) / totalUnits : 0, output);
            progress?.Report(new DownloadProgress { Done = 0, Total = 0, Fraction = 0, OutputPath = output });
            var limiter = new RateLimiter(o.LimitBytesPerSec);

            async Task<(string? Err, string Sha)> DownloadTrack(DashTrack plan, string target, bool video)
            {
                string label = video ? "video" : "audio";
                if (!o.Force && File.Exists(target) && new FileInfo(target).Length > 0)
                {
                    long existLen = new FileInfo(target).Length;
                    Interlocked.Add(ref progressBytes, existLen);
                    Interlocked.Add(ref segDoneBytes, existLen);
                    Interlocked.Add(ref completedUnits, UnitsOf(plan));
                    return (null, "");
                }

                string sidecar = target + ".lensing-dash";
                string indexPath = Path.Combine(sidecar, "index.txt");
                string fingerprint = DashFingerprint(plan);

                string? oldIndex = null;
                if (File.Exists(indexPath))
                {
                    try { oldIndex = File.ReadAllText(indexPath); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { oldIndex = null; }
                }
                bool keepCache = !o.Force && oldIndex != null && oldIndex == fingerprint;
                if (!keepCache)
                {
                    try
                    {
                        if (Directory.Exists(sidecar)) Directory.Delete(sidecar, true);
                        Directory.CreateDirectory(sidecar);
                        File.WriteAllText(indexPath, fingerprint);
                    }
                    catch (Exception ex) { return ("DASH cache directory init failed: " + ex.Message, ""); }
                }
                try { foreach (var tmp in Directory.GetFiles(sidecar, "*.tmp")) TryDeleteQuiet(tmp); } catch { }

                string sizeLogPath = Path.Combine(sidecar, "sizes.txt");
                var expectedSizes = new ConcurrentDictionary<int, long>();
                if (keepCache && File.Exists(sizeLogPath))
                {
                    try
                    {
                        foreach (var line in File.ReadAllLines(sizeLogPath))
                        {
                            int colon = line.IndexOf(':');
                            if (colon <= 0) continue;
                            if (int.TryParse(line.AsSpan(0, colon), NumberStyles.Integer, CultureInfo.InvariantCulture, out int si) &&
                                long.TryParse(line.AsSpan(colon + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out long sl) &&
                                si >= 0 && sl > 0)
                                expectedSizes[si] = sl;
                        }
                    }
                    catch { }
                }
                var sizeLogLock = new object();

                void NoteSegmentSize(int idx, string path)
                {
                    long len = new FileInfo(path).Length;
                    expectedSizes[idx] = len;
                    lock (sizeLogLock)
                    {
                        try
                        {
                            File.AppendAllText(sizeLogPath, idx.ToString(CultureInfo.InvariantCulture) + ":" +
                                len.ToString(CultureInfo.InvariantCulture) + "\n");
                        }
                        catch { }
                    }
                }

                void AddUnitDone(string path)
                {
                    long len = new FileInfo(path).Length;
                    Interlocked.Add(ref segDoneBytes, len);
                    Interlocked.Increment(ref completedUnits);
                }

                // init 先拉并校验：init 地址错了立即失败，不让整轨分片白下。
                string initFile = Path.Combine(sidecar, "init.bin");
                if (plan.Init != null)
                {
                    long ifrom = plan.Init.HasRange ? plan.Init.Offset : -1;
                    long ito = plan.Init.HasRange ? plan.Init.Offset + plan.Init.Length - 1 : -1;
                    bool initOk = File.Exists(initFile) && new FileInfo(initFile).Length > 0 &&
                                  (!plan.Init.HasRange || new FileInfo(initFile).Length == plan.Init.Length);
                    if (initOk)
                    {
                        Interlocked.Add(ref progressBytes, new FileInfo(initFile).Length);
                    }
                    else
                    {
                        TryDeleteQuiet(initFile);
                        try
                        {
                            int initMax = Math.Max(0, o.Retries) + 1;
                            for (int ia = 1; ; ia++)
                            {
                                try
                                {
                                    await FetchSegmentFileOnceAsync(client, o, plan.Init.Url, ifrom, ito,
                                        limiter, initFile, ct, n => Interlocked.Add(ref progressBytes, n));
                                    break;
                                }
                                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                                catch (Exception iex) when (iex is not FatalHttpException and not DiskWriteException)
                                {
                                    if (ia >= initMax) throw;
                                    await Task.Delay(SegmentRetryDelayMs(iex, ia), ct);
                                }
                            }
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                        catch (Exception iex)
                        {
                            return ("DASH " + label + " init segment failed: " + DescribeRequestError(iex), "");
                        }
                    }
                    AddUnitDone(initFile);
                }

                int resumed = 0;
                int workers = Math.Max(1, Math.Min(DownloadLimits.MaxThreads, o.Threads));
                int maxAttempts = Math.Max(0, o.Retries) + 1;
                var workQ = new ConcurrentQueue<int>(Enumerable.Range(0, plan.Segments.Count));
                var attemptsUsed = new int[plan.Segments.Count];
                int requeuedCount = 0;
                Exception? failure = null;
                using var trackCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var tasks = new List<Task>();
                for (int w = 0; w < Math.Min(workers, plan.Segments.Count); w++)
                {
                    tasks.Add(Task.Run(async () =>
                    {
                        try
                        {
                            while (!trackCts.IsCancellationRequested && workQ.TryDequeue(out int i))
                            {
                                string file = Path.Combine(sidecar, "seg_" + i.ToString("00000", CultureInfo.InvariantCulture) + ".bin");
                                try
                                {
                                    var seg = plan.Segments[i];
                                    long flen = File.Exists(file) ? new FileInfo(file).Length : 0;
                                    bool sizeMatches = !expectedSizes.TryGetValue(i, out long recLen) || flen == recLen;
                                    bool cached = flen > 0 && (!seg.HasRange || flen == seg.Length) && sizeMatches;
                                    if (cached)
                                    {
                                        Interlocked.Add(ref progressBytes, flen);
                                        Interlocked.Increment(ref resumed);
                                        AddUnitDone(file);
                                        continue;
                                    }

                                    if (File.Exists(file)) TryDeleteQuiet(file);
                                    attemptsUsed[i]++;
                                    long from = seg.HasRange ? seg.Offset : -1;
                                    long to = seg.HasRange ? seg.Offset + seg.Length - 1 : -1;
                                    long got = await FetchSegmentFileOnceAsync(client, o, seg.Url, from, to,
                                        limiter, file, trackCts.Token, n => Interlocked.Add(ref progressBytes, n));
                                    expectedSizes[i] = got;
                                    NoteSegmentSize(i, file);
                                    AddUnitDone(file);
                                }
                                catch (OperationCanceledException) when (trackCts.IsCancellationRequested)
                                {
                                    throw;
                                }
                                catch (Exception segEx) when (segEx is FatalHttpException or DiskWriteException)
                                {
                                    Interlocked.CompareExchange(ref failure, segEx, null);
                                    trackCts.Cancel();
                                    break;
                                }
                                catch (Exception segEx) when (!trackCts.IsCancellationRequested)
                                {
                                    // 预算内未用完：退避后排到队尾让其它分片先下，总尝试次数仍严格不超过 o.Retries + 1。
                                    if (attemptsUsed[i] >= maxAttempts)
                                    {
                                        Interlocked.CompareExchange(ref failure, segEx, null);
                                        trackCts.Cancel();
                                        break;
                                    }
                                    int delayMs = SegmentRetryDelayMs(segEx, attemptsUsed[i]);
                                    await Task.Delay(delayMs, trackCts.Token);
                                    Interlocked.Increment(ref requeuedCount);
                                    workQ.Enqueue(i);
                                }
                            }
                        }
                        catch (OperationCanceledException) when (trackCts.IsCancellationRequested) { }
                        catch (Exception ex)
                        {
                            Interlocked.CompareExchange(ref failure, ex, null);
                            trackCts.Cancel();
                        }
                    }));
                }
                await Task.WhenAll(tasks);
                ct.ThrowIfCancellationRequested();
                if (failure != null)
                    return ("DASH " + label + " segments failed: " + DescribeRequestError(failure), "");
                if (requeuedCount > 0)
                    Note(o, "DASH " + label + ": deferred retry pass (" + requeuedCount + " requeued attempt(s))");

                // 拼接：init + segs → target（边拷贝边算 SHA-256，不再整盘二次读哈希）
                string assembling = target + ".assembling";
                string sha;
                try
                {
                    await using (var outFs = new FileStream(assembling, FileMode.Create, FileAccess.Write, FileShare.None,
                                     1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan))
                    using (var sha256 = SHA256.Create())
                    {
                        var buffer = new byte[1 << 20];
                        if (plan.Init != null)
                            await CopyHashedAsync(Path.Combine(sidecar, "init.bin"), outFs, sha256, buffer, ct);
                        for (int i = 0; i < plan.Segments.Count; i++)
                        {
                            string file = Path.Combine(sidecar, "seg_" + i.ToString("00000", CultureInfo.InvariantCulture) + ".bin");
                            if (!File.Exists(file)) return ("DASH segment missing: " + i, "");
                            await CopyHashedAsync(file, outFs, sha256, buffer, ct);
                        }
                        await outFs.FlushAsync(ct);
                        sha256.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                        sha = sha256.Hash != null ? Convert.ToHexString(sha256.Hash).ToLowerInvariant() : "";
                    }
                    File.Move(assembling, target, true);
                }
                finally
                {
                    TryDeleteQuiet(assembling);
                }
                try { Directory.Delete(sidecar, true); } catch { }
                if (resumed > 0)
                    Note(o, "DASH " + label + ": " + plan.Segments.Count + " segments, resumed " + resumed);
                return (null, sha);
            }

            string videoSha = "", audioSha = "";
            if (videoPlan != null)
            {
                var (verr, vsha) = await DownloadTrack(videoPlan, both ? videoTmp : output, true);
                if (verr != null) return Fail(verr, sw.Elapsed.TotalSeconds, 6);
                videoSha = vsha;
            }
            if (audioPlan != null)
            {
                var (aerr, asha) = await DownloadTrack(audioPlan, both ? audioTmp : output, false);
                if (aerr != null) return Fail(aerr, sw.Elapsed.TotalSeconds, 6);
                audioSha = asha;
            }
            pump.Dispose();

            string shaOut;
            if (both)
            {
                bool muxed = false;
                string? ffmpeg = FindFfmpeg();
                if (ffmpeg != null)
                {
                    try
                    {
                        var run = await RunProcessAsync(ffmpeg, new[]
                        {
                            "-hide_banner", "-loglevel", "error", "-y",
                            "-i", videoTmp, "-i", audioTmp,
                            "-c", "copy", "-movflags", "+faststart", output
                        }, ct);
                        muxed = run.Ok;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { muxed = false; }
                }
                if (!muxed)
                {
                    string audioOut = Path.Combine(Path.GetDirectoryName(output) ?? dir,
                        Path.GetFileNameWithoutExtension(output) + ".audio.m4a");
                    try { if (File.Exists(output)) File.Delete(output); } catch { }
                    File.Move(videoTmp, output, true);
                    try { if (File.Exists(audioOut)) File.Delete(audioOut); } catch { }
                    File.Move(audioTmp, audioOut, true);
                    Note(o, ffmpeg == null
                        ? "Note: ffmpeg not found: saved video only; audio kept as " + audioOut
                        : "Note: ffmpeg mux failed: saved video only; audio kept as " + audioOut);
                    shaOut = videoSha.Length > 0 ? videoSha : HashFile(output, ct);
                }
                else
                {
                    try { File.Delete(videoTmp); } catch { }
                    try { File.Delete(audioTmp); } catch { }
                    shaOut = HashFile(output, ct);
                }
            }
            else
            {
                string trackSha = videoSha.Length > 0 ? videoSha : audioSha;
                shaOut = trackSha.Length > 0 ? trackSha : HashFile(output, ct);
            }

            if (!File.Exists(output)) return DashFail("cannot finalize DASH output");
            long size = new FileInfo(output).Length;
            progress?.Report(new DownloadProgress { Done = size, Total = size, Fraction = 1, OutputPath = output });
            return new DownloadResult
            {
                Ok = true, ExitCode = 0, OutputPath = output, Size = size, Sha256 = shaOut,
                Seconds = sw.Elapsed.TotalSeconds
            };
        }
        finally
        {
            ReleaseOutput(output);
            TryDeleteQuiet(output + ".assembling");
            TryDeleteQuiet(videoTmp + ".assembling");
            TryDeleteQuiet(audioTmp + ".assembling");
        }
    }

    private static async Task<byte[]> FetchDashSmallRangeAsync(HttpClient client, DownloadOptions o,
        DashSegment seg, CancellationToken ct)
    {
        Exception? last = null;
        int attempts = Math.Max(0, o.Retries) + 1;
        long from = seg.HasRange ? seg.Offset : -1;
        long to = seg.HasRange ? seg.Offset + seg.Length - 1 : -1;
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var ms = new MemoryStream();
                await StreamSegmentCoreAsync(client, o, seg.Url, from, to, null, ms, ct, null);
                return ms.ToArray();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is not FatalHttpException and not DiskWriteException)
            {
                last = ex;
                if (attempt + 1 < attempts)
                {
                    TimeSpan? ra = (ex as RetryAfterException)?.RetryAfter;
                    int delayMs = ra.HasValue
                        ? (int)Math.Clamp(ra.Value.TotalMilliseconds, 50, 120_000)
                        : Math.Min(2000, 400 * (attempt + 1));
                    await Task.Delay(delayMs, ct);
                }
            }
        }
        throw new IOException(last?.Message ?? "DASH indexRange fetch failed", last);
    }
}

