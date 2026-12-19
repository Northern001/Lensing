using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace Lensing.App;

/// <summary>通配符 URL 展开："img_[001-200].png" → 200 个 URL（端口 1000 个以内）。</summary>
public static class UrlPattern
{
    public static List<string> Expand(string url)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(url)) return result;
        for (int i = 0; i + 4 < url.Length; i++)
        {
            if (url[i] != '[') continue;
            int dash = url.IndexOf('-', i + 1);
            if (dash < 0) continue;
            int close = url.IndexOf(']', dash + 1);
            if (close < 0) continue;
            string a = url.Substring(i + 1, dash - i - 1);
            string b = url.Substring(dash + 1, close - dash - 1);
            if (!AllDigits(a) || !AllDigits(b)) continue;
            if (!ulong.TryParse(a, out ulong start) || !ulong.TryParse(b, out ulong end)) continue;
            if (start > end || end - start + 1 > 1000) continue;
            string prefix = url.Substring(0, i);
            string suffix = url.Substring(close + 1);
            int width = a.Length;
            for (ulong n = start; n <= end; n++)
            {
                string num = n.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (num.Length < width) num = num.PadLeft(width, '0');
                result.Add(prefix + num + suffix);
            }
            return result;
        }
        return result;
    }

    private static bool AllDigits(string s)
    {
        if (s.Length == 0 || s.Length > 9) return false;
        foreach (char c in s) if (c < '0' || c > '9') return false;
        return true;
    }
}

public sealed class GrabOptions
{
    public string Url = "";
    public int Depth = 1;
    public List<string> Accept = new();
    public List<string> Reject = new();
    public long MinSize, MaxSize;
    public int MaxPages = 100, MaxFiles = 200;
    public bool AnyHost, Force, Quiet;
    public string Dir = "";
    public string Proxy = "";
    public List<string> Headers = new();
    public string Cookie = "";
    public string AuthUser = "", AuthPass = "";
    public int Threads = 4, Retries = 3;
    public long LimitBytesPerSec;
    public string UserAgent = "Lensing/" + CoreEnv.Version + " (Windows)";
}

/// <summary>整站抓取：BFS 爬 HTML 页、按扩展名/大小过滤、镜像到 &lt;dir&gt;/&lt;host_port&gt;/&lt;url path&gt;。</summary>
public static class Grabber
{
    private static readonly HashSet<string> HtmlExts = new(StringComparer.OrdinalIgnoreCase)
    {
        "html", "htm", "shtml", "xhtml", "php", "asp", "aspx", "jsp", "do", "cgi"
    };

    private static readonly HashSet<string> DefaultAssetExts = new(StringComparer.OrdinalIgnoreCase)
    {
        "zip", "7z", "rar", "tar", "gz", "xz", "bz2", "iso", "img", "exe", "msi",
        "apk", "dmg", "deb", "rpm", "bin", "pdf", "epub", "mobi", "azw3",
        "mp4", "mkv", "webm", "flv", "avi", "mov", "wmv", "m4s", "m3u8", "mpd",
        "mp3", "flac", "wav", "m4a", "aac", "ogg", "opus",
        "doc", "docx", "xls", "xlsx", "ppt", "pptx", "txt", "csv"
    };

    private static readonly Regex LinkRx = new(
        @"(?i)\b(?:href|src)\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.Compiled);

    private sealed record LinkParts(bool Ok, string Scheme, string Authority, string Host, string Path);

    private static LinkParts ParseUrl(string url)
    {
        if (string.IsNullOrEmpty(url)) return new LinkParts(false, "", "", "", "");
        int s = url.IndexOf("://", StringComparison.Ordinal);
        if (s <= 0) return new LinkParts(false, "", "", "", "");
        string scheme = url.Substring(0, s).ToLowerInvariant();
        if (scheme != "http" && scheme != "https") return new LinkParts(false, "", "", "", "");
        int a = s + 3;
        int e = -1;
        for (int i = a; i < url.Length; i++)
        {
            if (url[i] == '/' || url[i] == '?' || url[i] == '#') { e = i; break; }
        }
        string authority = e < 0 ? url.Substring(a) : url.Substring(a, e - a);
        if (authority.Length == 0) return new LinkParts(false, "", "", "", "");
        int at = authority.LastIndexOf('@');
        if (at >= 0) authority = authority.Substring(at + 1);
        string hostport = authority.ToLowerInvariant();
        string host;
        if (hostport.StartsWith("[", StringComparison.Ordinal))
        {
            int close = hostport.IndexOf(']');
            host = close < 0 ? hostport : hostport.Substring(0, close + 1);
        }
        else
        {
            int colon = hostport.LastIndexOf(':');
            host = colon < 0 ? hostport : hostport.Substring(0, colon);
        }
        string path;
        if (e < 0) path = "/";
        else if (url[e] == '/' || url[e] == '?')
        {
            int cut = url.IndexOfAny(new[] { '?', '#' }, e);
            string p = cut < 0 ? url.Substring(e) : url.Substring(e, cut - e);
            path = p.Length == 0 ? "/" : p;
        }
        else path = "/";
        return new LinkParts(true, scheme, authority, host, path);
    }

    private static string NormalizedAuthority(LinkParts u)
    {
        string a = u.Authority.ToLowerInvariant();
        string suffix = u.Scheme == "https" ? ":443" : ":80";
        if (a.Length > suffix.Length && a.EndsWith(suffix, StringComparison.Ordinal))
            a = a.Substring(0, a.Length - suffix.Length);
        return a;
    }

    private static string LastComponent(LinkParts u)
    {
        string path = u.Path;
        if (path.EndsWith("/", StringComparison.Ordinal)) return "";
        int slash = path.LastIndexOf('/');
        return slash < 0 ? path : path.Substring(slash + 1);
    }

    private static string ExtOf(string url)
    {
        var u = ParseUrl(url);
        if (!u.Ok) return "";
        string name = LastComponent(u).ToLowerInvariant();
        int dot = name.LastIndexOf('.');
        if (dot < 0 || dot + 1 >= name.Length) return "";
        return name.Substring(dot + 1);
    }

    private static bool IsPageCandidate(string url)
    {
        var u = ParseUrl(url);
        if (!u.Ok) return false;
        if (u.Path.EndsWith("/", StringComparison.Ordinal)) return true;
        string name = LastComponent(u);
        int dot = name.LastIndexOf('.');
        if (dot < 0) return true;
        return HtmlExts.Contains(name.Substring(dot + 1));
    }

    private static bool AcceptAsset(GrabOptions o, string url)
    {
        string ext = ExtOf(url);
        if (ext.Length == 0) return false;
        foreach (var r in o.Reject) if (string.Equals(r, ext, StringComparison.OrdinalIgnoreCase)) return false;
        if (o.Accept.Count == 0) return DefaultAssetExts.Contains(ext);
        foreach (var a in o.Accept)
        {
            if (a == "*") return !HtmlExts.Contains(ext);
            if (string.Equals(a, ext, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static string OutputPathFor(GrabOptions o, string url)
    {
        var u = ParseUrl(url);
        if (!u.Ok) return "";
        string hostDir = u.Authority.Replace(':', '_');
        hostDir = DownloadEngine.CleanFileName(hostDir);
        if (hostDir.Length == 0) hostDir = "site";
        string root = string.IsNullOrEmpty(o.Dir) ? Directory.GetCurrentDirectory() : o.Dir;
        string p = Path.Combine(root, hostDir);
        bool trailingSlash = u.Path.EndsWith("/", StringComparison.Ordinal);
        var segs = u.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var raw in segs)
        {
            string w = DownloadEngine.CleanFileName(Uri.UnescapeDataString(raw));
            if (w.Length == 0 || w == "." || w == "..") continue;
            p = Path.Combine(p, w);
        }
        if (trailingSlash || segs.Length == 0 || Path.GetFileName(p).Length == 0)
            p = Path.Combine(p, "index.bin");
        return p;
    }

    private static string HtmlDecode(string s) => WebUtility.HtmlDecode(s ?? "");

    private static void ExtractLinks(string html, List<string> output)
    {
        foreach (Match m in LinkRx.Matches(html))
        {
            string val = m.Groups[1].Success ? m.Groups[1].Value
                : m.Groups[2].Success ? m.Groups[2].Value
                : m.Groups[3].Value;
            output.Add(HtmlDecode(val));
        }
    }

    private static string StripFragment(string url)
    {
        int hash = url.IndexOf('#');
        return hash >= 0 ? url.Substring(0, hash) : url;
    }

    private static string Resolve(string baseUrl, string rel)
    {
        rel = rel.Trim();
        if (rel.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            rel.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return rel;
        try { return new Uri(new Uri(baseUrl), rel).ToString(); }
        catch { return rel; }
    }

    private static HttpClient MakeClient(GrabOptions o)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(20)
        };
        string proxy = (o.Proxy ?? "").Trim();
        if (proxy.Length > 0)
        {
            string spec = proxy.Contains("://", StringComparison.Ordinal) ? proxy : "http://" + proxy;
            if (Uri.TryCreate(spec, UriKind.Absolute, out var pu))
            {
                var webProxy = new WebProxy(pu);
                if (!string.IsNullOrEmpty(pu.UserInfo))
                {
                    var bits = pu.UserInfo.Split(':', 2);
                    webProxy.Credentials = new NetworkCredential(
                        Uri.UnescapeDataString(bits[0]),
                        bits.Length > 1 ? Uri.UnescapeDataString(bits[1]) : "");
                }
                handler.Proxy = webProxy;
                handler.UseProxy = true;
            }
        }
        if (!string.IsNullOrEmpty(o.AuthUser))
        {
            handler.Credentials = new NetworkCredential(o.AuthUser, o.AuthPass ?? "");
            handler.PreAuthenticate = true;
        }
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", o.UserAgent);
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "text/html,*/*;q=0.8");
        return client;
    }

    private static bool HasHeader(List<string> headers, string name)
    {
        foreach (var h in headers)
        {
            int c = h.IndexOf(':');
            if (c > 0 && string.Equals(h.Substring(0, c).Trim(), name, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static List<string> HeadersWithReferer(GrabOptions o, string referer)
    {
        var list = new List<string>(o.Headers);
        if (!string.IsNullOrEmpty(referer) && !HasHeader(list, "Referer"))
            list.Add("Referer: " + referer);
        if (!string.IsNullOrEmpty(o.Cookie) && !HasHeader(list, "Cookie"))
            list.Add("Cookie: " + o.Cookie);
        return list;
    }

    private static async Task<string?> FetchPageAsync(HttpClient client, string url, IEnumerable<string> headers,
        CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(url));
            foreach (var h in headers)
            {
                int c = h.IndexOf(':');
                if (c <= 0) continue;
                req.Headers.TryAddWithoutValidation(h.Substring(0, c).Trim(), h.Substring(c + 1).Trim());
            }
            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadAsStringAsync(ct);
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    public static async Task<int> RunAsync(GrabOptions o, Action<string> outLine, Action<string> errLine,
        CancellationToken ct)
    {
        var start = ParseUrl(o.Url);
        if (!start.Ok)
        {
            errLine("[grab] ERROR: start URL must be http(s)");
            return 2;
        }
        if (!HasHeader(o.Headers, "User-Agent")) o.Headers.Add("User-Agent: " + o.UserAgent);
        if (!HasHeader(o.Headers, "Accept")) o.Headers.Add("Accept: text/html,*/*;q=0.8");
        string startAuthority = NormalizedAuthority(start);

        using var client = MakeClient(o);
        var pages = new Queue<(string Url, int Depth, string Referer)>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var assets = new List<string>();
        var assetSeen = new HashSet<string>(StringComparer.Ordinal);
        var assetReferer = new Dictionary<string, string>(StringComparer.Ordinal);
        int pagesFetched = 0, filesFound = 0;

        void AddAsset(string url, string referer)
        {
            if (assets.Count >= o.MaxFiles) return;
            if (!assetSeen.Add(url)) return;
            assets.Add(url);
            assetReferer[url] = referer;
            filesFound++;
        }

        if (!IsPageCandidate(o.Url)) AddAsset(o.Url, "");
        else pages.Enqueue((o.Url, 0, ""));

        while (pages.Count > 0 && pagesFetched < o.MaxPages && !ct.IsCancellationRequested)
        {
            var page = pages.Dequeue();
            if (!visited.Add(page.Url)) continue;
            pagesFetched++;
            string? html = await FetchPageAsync(client, page.Url, HeadersWithReferer(o, page.Referer), ct);
            if (html == null)
            {
                if (!o.Quiet) outLine("[grab] Page failed: " + page.Url);
                continue;
            }
            var links = new List<string>();
            ExtractLinks(html, links);
            if (!o.Quiet)
                outLine("[grab] Page " + pagesFetched + ": " + page.Url + " (" + links.Count + " links)");
            foreach (var raw in links)
            {
                string link = (raw ?? "").Trim();
                if (link.Length == 0 || link[0] == '#') continue;
                string low = link.ToLowerInvariant();
                if (low.StartsWith("mailto:") || low.StartsWith("javascript:") ||
                    low.StartsWith("data:") || low.StartsWith("tel:")) continue;
                link = StripFragment(Resolve(page.Url, link));
                var lp = ParseUrl(link);
                if (!lp.Ok) continue;
                if (!o.AnyHost && NormalizedAuthority(lp) != startAuthority) continue;
                if (IsPageCandidate(link))
                {
                    if (page.Depth + 1 <= o.Depth && visited.Count + pages.Count < o.MaxPages * 2)
                        pages.Enqueue((link, page.Depth + 1, page.Url));
                }
                else if (AcceptAsset(o, link))
                {
                    AddAsset(link, page.Url);
                }
            }
        }

        if (!o.Quiet)
            outLine("[grab] Crawled " + pagesFetched + " page(s), found " + filesFound + " file(s)");

        var engine = new DownloadEngine();
        int saved = 0, skipped = 0, skippedExisting = 0, failed = 0;
        long totalBytes = 0;
        bool cancelled = ct.IsCancellationRequested;
        var outputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var url in assets)
        {
            if (ct.IsCancellationRequested) { cancelled = true; break; }
            string outPath = OutputPathFor(o, url);
            if (outPath.Length == 0) { skipped++; continue; }
            if (!outputs.Add(outPath)) { skipped++; continue; }
            if (File.Exists(outPath) && !o.Force)
            {
                skippedExisting++;
                if (!o.Quiet) outLine("[grab] Skip (exists): " + outPath);
                continue;
            }
            if (File.Exists(outPath) && o.Force)
            {
                try { File.Delete(outPath); } catch { }
            }
            var headers = HeadersWithReferer(o, assetReferer.TryGetValue(url, out var rf) ? rf : "");
            if (o.MinSize > 0 || o.MaxSize > 0)
            {
                try
                {
                    var pr = await engine.ProbeAsync(url, o.Proxy, headers, o.Cookie, "", ct, o.UserAgent, o.AuthUser, o.AuthPass);
                    if (pr.Ok && pr.Size > 0)
                    {
                        if ((o.MinSize > 0 && pr.Size < o.MinSize) || (o.MaxSize > 0 && pr.Size > o.MaxSize))
                        {
                            skipped++;
                            if (!o.Quiet)
                                outLine("[grab] Skip (size " + Fmt.Bytes(pr.Size) + "): " + url);
                            continue;
                        }
                    }
                }
                catch (OperationCanceledException) { cancelled = true; break; }
                catch { }
            }
            string? parent = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            var dl = new DownloadOptions
            {
                Url = url,
                OutputPath = outPath,
                Force = o.Force,
                Threads = Math.Clamp(o.Threads, DownloadLimits.MinThreads, DownloadLimits.MaxThreads),
                Retries = o.Retries,
                LimitBytesPerSec = o.LimitBytesPerSec,
                Proxy = o.Proxy,
                Headers = headers,
                Cookie = o.Cookie,
                UserAgent = o.UserAgent
            };
            DownloadResult r;
            try
            {
                r = await engine.DownloadAsync(dl, null, ct);
            }
            catch (OperationCanceledException) { cancelled = true; break; }
            if (ct.IsCancellationRequested) { cancelled = true; break; }
            if (r.Ok)
            {
                saved++;
                totalBytes += r.Size;
                outLine("[grab] Saved: " + outPath + " (" + Fmt.Bytes(r.Size) + ")");
            }
            else
            {
                failed++;
                errLine("[grab] Failed: " + url + " (" + r.Error + ")");
            }
        }
        if (cancelled && !o.Quiet) outLine("[grab] Cancelled");
        outLine("[grab] Done: " + saved + " saved, " + skippedExisting + " already existed, " +
                skipped + " skipped, " + failed + " failed");
        return failed > 0 ? 5 : 0;
    }
}
