using System.Diagnostics;
using System.Globalization;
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
        public string InitUrl = "";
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

    /// <summary>解析单个 Representation 的初始化分片与媒体分片列表。</summary>
    private static bool BuildDashTrack(XElement period, XElement aset, XElement rep,
        string baseUrl, double periodDuration, DashTrack plan, out string error)
    {
        error = "";
        plan.RepId = Attr(rep, "id");
        long.TryParse(Attr(rep, "bandwidth"), NumberStyles.Integer, CultureInfo.InvariantCulture, out plan.Bandwidth);
        if (plan.Bandwidth == 0)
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
            ulong.TryParse(tpl.Get("startnumber", "1"), NumberStyles.Integer, CultureInfo.InvariantCulture, out startNumber);
            string initTpl = tpl.Get("initialization");
            if (initTpl.Length > 0)
                plan.InitUrl = ResolveDashUrl(baseUrl, FillDashTemplate(initTpl, plan.RepId, plan.Bandwidth,
                    false, 0, false, 0));

            var urls = new List<string>();
            if (tpl.Timeline != null)
            {
                ulong t = 0, index = 0;
                foreach (var sk in ChildEls(tpl.Timeline, "S"))
                {
                    ulong d = 0;
                    ulong.TryParse(Attr(sk, "d"), NumberStyles.Integer, CultureInfo.InvariantCulture, out d);
                    if (d == 0) { error = "DASH SegmentTimeline S@d is missing"; return false; }
                    long.TryParse(Attr(sk, "r"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long r);
                    if (r < 0) r = 0;
                    string tAttr = Attr(sk, "t");
                    if (tAttr.Length > 0)
                        ulong.TryParse(tAttr, NumberStyles.Integer, CultureInfo.InvariantCulture, out t);
                    for (long k = 0; k <= r; k++)
                    {
                        urls.Add(ResolveDashUrl(baseUrl, FillDashTemplate(media, plan.RepId, plan.Bandwidth,
                            true, startNumber + index, true, t)));
                        t += d;
                        index++;
                        if (urls.Count > 100000) { error = "too many DASH segments"; return false; }
                    }
                }
                if (urls.Count == 0) { error = "DASH SegmentTimeline has no segments"; return false; }
            }
            else
            {
                string durAttr = tpl.Get("duration");
                if (durAttr.Length == 0 || periodDuration <= 0)
                {
                    error = "DASH SegmentTemplate needs SegmentTimeline or duration plus a Period duration";
                    return false;
                }
                if (!double.TryParse(durAttr, NumberStyles.Float, CultureInfo.InvariantCulture, out double segDuration) ||
                    segDuration <= 0)
                {
                    error = "invalid DASH segment duration";
                    return false;
                }
                double count = Math.Ceiling(periodDuration * timescale / segDuration);
                if (count < 1 || count > 100000) { error = "unreasonable DASH segment count"; return false; }
                for (int i = 0; i < (int)count; i++)
                {
                    urls.Add(ResolveDashUrl(baseUrl, FillDashTemplate(media, plan.RepId, plan.Bandwidth,
                        true, startNumber + (ulong)i, false, 0)));
                }
            }
            foreach (var u in urls) plan.Segments.Add(new DashSegment { Url = u });
        }
        else
        {
            XElement? list = ChildEl(rep, "SegmentList") ?? ChildEl(aset, "SegmentList");
            if (list == null)
            {
                error = "DASH SegmentBase/on-demand manifests are not supported yet";
                return false;
            }
            var init = ChildEl(list, "Initialization");
            if (init != null)
            {
                string src = Attr(init, "sourceURL");
                if (src.Length > 0) plan.InitUrl = ResolveDashUrl(baseUrl, src);
            }
            foreach (var k in ChildEls(list, "SegmentURL"))
            {
                string m = Attr(k, "media");
                if (m.Length == 0) continue;
                var seg = new DashSegment { Url = ResolveDashUrl(baseUrl, m) };
                string range = Attr(k, "mediaRange");
                int dash = range.IndexOf('-');
                if (dash > 0 &&
                    long.TryParse(range.Substring(0, dash), NumberStyles.Integer, CultureInfo.InvariantCulture, out long a) &&
                    long.TryParse(range.Substring(dash + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out long b) &&
                    b > a)
                {
                    seg.Offset = a;
                    seg.Length = b - a + 1;
                }
                plan.Segments.Add(seg);
            }
            if (plan.Segments.Count == 0) { error = "DASH SegmentList has no SegmentURL entries"; return false; }
        }
        plan.Duration = periodDuration;
        return true;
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
            return DashFail("cannot fetch DASH manifest: " + ex.Message);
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
        string output;
        if (!string.IsNullOrWhiteSpace(o.OutputPath))
        {
            string requested = o.OutputPath.Trim();
            output = Path.IsPathRooted(requested) ? requested : Path.Combine(dir, requested);
            string parent = Path.GetDirectoryName(output) ?? dir;
            if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
            string name = CleanFileName(Path.GetFileName(output));
            if (name.Length == 0) name = "download";
            if (Path.GetExtension(name).Length == 0) name += defaultExt;
            output = Path.Combine(parent, name);
        }
        else
        {
            string name = CleanFileName(Fmt.GuessName(o.Url));
            if (name.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - 4);
            if (name.Length == 0) name = "dash";
            output = Path.Combine(dir, name + defaultExt);
        }
        if (o.EnforceExistsConflict && !o.Force && !o.AutoRename &&
            (File.Exists(output) || Directory.Exists(output + ".video.mp4")))
            return Fail("output file already exists (use --force to overwrite)", sw.Elapsed.TotalSeconds, 2);

        string videoTmp = output + ".video.mp4";
        string audioTmp = output + ".audio.m4a";

        long doneBytes = 0;
        using var pump = new ProgressPump(progress, () => Interlocked.Read(ref doneBytes), () => 0, null);

        async Task<DownloadResult?> DownloadTrack(XElement rep, XElement aset, string baseUrl,
            string target, bool video, int trackIndex)
        {
            var plan = new DashTrack();
            if (!BuildDashTrack(period, aset, rep, baseUrl, periodDuration, plan, out string perr))
            {
                DashFail(perr);
                return Fail(perr, sw.Elapsed.TotalSeconds, 6);
            }
            if (!o.Force && File.Exists(target) && new FileInfo(target).Length > 0) return null;

            string sidecar = target + ".lensing-dash";
            string fingerprint = "dash v1\n" + o.Url + "\n" + plan.RepId + "\n" +
                                 plan.Segments.Count + "\n" + (plan.InitUrl.Length > 0 ? "1" : "0");
            if (o.Force || !Directory.Exists(sidecar) || !File.Exists(Path.Combine(sidecar, "index.txt")) ||
                File.ReadAllText(Path.Combine(sidecar, "index.txt")) != fingerprint)
            {
                if (Directory.Exists(sidecar)) Directory.Delete(sidecar, true);
                Directory.CreateDirectory(sidecar);
                File.WriteAllText(Path.Combine(sidecar, "index.txt"), fingerprint);
            }

            int workers = Math.Max(1, Math.Min(DownloadLimits.MaxThreads, o.Threads));
            int nextIndex = -1;
            Exception? failure = null;
            using var trackCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var tasks = new List<Task>();
            int resumed = 0;
            for (int w = 0; w < Math.Min(workers, plan.Segments.Count); w++)
            {
                tasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        while (true)
                        {
                            int i = Interlocked.Increment(ref nextIndex);
                            if (i >= plan.Segments.Count) break;
                            string file = Path.Combine(sidecar, "seg_" + i.ToString("00000", CultureInfo.InvariantCulture) + ".bin");
                            if (File.Exists(file) && new FileInfo(file).Length > 0)
                            {
                                Interlocked.Add(ref doneBytes, new FileInfo(file).Length);
                                Interlocked.Increment(ref resumed);
                                continue;
                            }
                            var seg = plan.Segments[i];
                            byte[] data = await FetchDashSegmentAsync(client, o, seg, trackCts.Token);
                            await File.WriteAllBytesAsync(file + ".tmp", data, trackCts.Token);
                            File.Move(file + ".tmp", file, true);
                            Interlocked.Add(ref doneBytes, data.Length);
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
            {
                string msg = failure is OperationCanceledException ? "已取消" : failure.Message;
                if (failure is not OperationCanceledException)
                    return Fail("DASH " + (video ? "video" : "audio") + " segments failed: " + msg,
                        sw.Elapsed.TotalSeconds, 6);
                throw failure;
            }
            if (!string.IsNullOrEmpty(plan.InitUrl))
            {
                string initFile = Path.Combine(sidecar, "init.bin");
                if (!File.Exists(initFile) || new FileInfo(initFile).Length == 0)
                {
                    byte[] init = await FetchDashSegmentAsync(client, o,
                        new DashSegment { Url = plan.InitUrl }, ct);
                    await File.WriteAllBytesAsync(initFile, init, ct);
                }
            }
            // 拼接：init + segs → target
            string assembling = target + ".assembling";
            await using (var outFs = new FileStream(assembling, FileMode.Create, FileAccess.Write, FileShare.None,
                             1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                if (!string.IsNullOrEmpty(plan.InitUrl))
                    await outFs.WriteAsync(await File.ReadAllBytesAsync(Path.Combine(sidecar, "init.bin"), ct), ct);
                for (int i = 0; i < plan.Segments.Count; i++)
                {
                    string file = Path.Combine(sidecar, "seg_" + i.ToString("00000", CultureInfo.InvariantCulture) + ".bin");
                    if (!File.Exists(file)) { return Fail("DASH segment missing: " + i, sw.Elapsed.TotalSeconds, 6); }
                    await using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read,
                        1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    await fs.CopyToAsync(outFs, 1 << 20, ct);
                }
                await outFs.FlushAsync(ct);
            }
            if (File.Exists(target)) File.Delete(target);
            File.Move(assembling, target, true);
            try { Directory.Delete(sidecar, true); } catch { }
            if (resumed > 0)
                Note(o, "DASH " + (video ? "video" : "audio") + ": " + plan.Segments.Count +
                        " segments, resumed " + resumed);
            return null;
        }

        DownloadResult? errResult;
        if (videoRep != null)
        {
            errResult = await DownloadTrack(videoRep, videoAs!, videoBase, both ? videoTmp : output, true, 0);
            if (errResult != null) return errResult;
        }
        if (audioRep != null)
        {
            errResult = await DownloadTrack(audioRep, audioAs!, audioBase, both ? audioTmp : output, false, 1);
            if (errResult != null) return errResult;
        }
        pump.Dispose();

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
            }
            else
            {
                try { File.Delete(videoTmp); } catch { }
                try { File.Delete(audioTmp); } catch { }
            }
        }

        if (!File.Exists(output)) return DashFail("cannot finalize DASH output");
        long size = new FileInfo(output).Length;
        string sha = HashFile(output, ct);
        return new DownloadResult
        {
            Ok = true, ExitCode = 0, OutputPath = output, Size = size, Sha256 = sha,
            Seconds = sw.Elapsed.TotalSeconds
        };
    }

    private async Task<byte[]> FetchDashSegmentAsync(HttpClient client, DownloadOptions o, DashSegment seg,
        CancellationToken ct)
    {
        Exception? last = null;
        int attempts = Math.Max(1, o.Retries + 1);
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(seg.Url));
                ApplyHeaders(req, o);
                if (seg.HasRange)
                    req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(seg.Offset, seg.Offset + seg.Length - 1);
                using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(ct);
                using var resp = await StallAsync(watchdog, ct,
                    t => client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, t), "连接超时");
                resp.EnsureSuccessStatusCode();
                byte[] data = await StallAsync(watchdog, ct, t => resp.Content.ReadAsByteArrayAsync(t), "读取超时");
                if (seg.HasRange && data.Length != seg.Length)
                    throw new IOException("segment length mismatch");
                return data;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                last = ex;
                if (attempt + 1 < attempts)
                    await Task.Delay(Math.Min(2000, 200 * (attempt + 1)), ct);
            }
        }
        throw new IOException("segment failed: " + last?.Message, last);
    }
}
