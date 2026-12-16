using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Lensing.App;

public sealed class DownloadOptions
{
    public string Url { get; set; } = "";
    public string OutputPath { get; set; } = "";
    public string Dir { get; set; } = "";
    public int Threads { get; set; } = 8;
    public int ChunkKiB { get; set; }
    public int Retries { get; set; } = 5;
    public long LimitBytesPerSec { get; set; }
    public string Proxy { get; set; } = "";
    public bool Force { get; set; }
    /// <summary>OutputPath 是本任务上次运行时定下的路径：允许接着用它旁边的分段目录。</summary>
    public bool ResumeOutput { get; set; }
    public List<string> Headers { get; set; } = new();
    public string Cookie { get; set; } = "";
    public string Referer { get; set; } = "";
    public List<string> Mirrors { get; set; } = new();
    public string AudioUrl { get; set; } = "";
    public static string DefaultUserAgent => "Lensing/" + App.Version + " (Windows)";
    public string UserAgent { get; set; } = DefaultUserAgent;
}

public sealed class DownloadProgress
{
    public long Done { get; set; }
    public long Total { get; set; }
    public double Speed { get; set; }
    public TimeSpan Eta { get; set; }
    public double? Fraction { get; set; }
    public string Note { get; set; } = "";
    public string OutputPath { get; set; } = "";
}

public sealed class DownloadResult
{
    public bool Ok { get; set; }
    public bool Cancelled { get; set; }
    public int ExitCode { get; set; }
    public string Error { get; set; } = "";
    public string OutputPath { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public double Seconds { get; set; }
    public string Note { get; set; } = "";
}

public sealed record ProbeInfo(
    bool Ok, int Status, long Size, bool Range, string FinalUrl,
    string FileName, string ContentType, string ETag, string Error);

public sealed partial class DownloadEngine
{
    public static readonly string[] ReservedNames =
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly HashSet<string> DangerousHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "range", "content-length", "connection", "transfer-encoding", "host", "if-range", "expect"
    };

    public static bool IsHttp(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) &&
        (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);

    public static bool IsHlsUrl(string url)
    {
        try
        {
            var path = new Uri(url).AbsolutePath;
            return path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return url.Contains(".m3u8", StringComparison.OrdinalIgnoreCase);
        }
    }

    public static bool IsDashUrl(string url)
    {
        try
        {
            return new Uri(url).AbsolutePath.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return url.Contains(".mpd", StringComparison.OrdinalIgnoreCase);
        }
    }

    // Windows 的系统代理（Clash 等）可能在程序启动之后才打开/关闭。
    // HttpClient 默认代理在进程里缓存第一次读到的设置，这里每次建连接时
    // 重新读环境变量 / 注册表，避免“浏览器能下、Lensing 连接超时”。
    private static IWebProxy? DetectSystemProxy()
    {
        try
        {
            string? env = Environment.GetEnvironmentVariable("HTTPS_PROXY")
                ?? Environment.GetEnvironmentVariable("https_proxy")
                ?? Environment.GetEnvironmentVariable("HTTP_PROXY")
                ?? Environment.GetEnvironmentVariable("http_proxy")
                ?? Environment.GetEnvironmentVariable("ALL_PROXY")
                ?? Environment.GetEnvironmentVariable("all_proxy");
            if (!string.IsNullOrWhiteSpace(env))
            {
                env = env.Trim();
                if (!env.Contains("://", StringComparison.Ordinal)) env = "http://" + env;
                if (Uri.TryCreate(env, UriKind.Absolute, out var envUri))
                    return new WebProxy(envUri) { BypassProxyOnLocal = true };
            }
        }
        catch { }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            if (key != null)
            {
                object? enabled = key.GetValue("ProxyEnable");
                bool on = enabled is int i && i != 0;
                string server = (key.GetValue("ProxyServer") as string ?? "").Trim();
                if (on && server.Length > 0)
                {
                    string picked = server;
                    if (server.Contains('=', StringComparison.Ordinal))
                    {
                        picked = "";
                        foreach (string part in server.Split(';', StringSplitOptions.RemoveEmptyEntries))
                        {
                            int eq = part.IndexOf('=');
                            if (eq <= 0) continue;
                            string proto = part.Substring(0, eq).Trim().ToLowerInvariant();
                            if (proto == "https") { picked = part.Substring(eq + 1).Trim(); break; }
                            if (proto == "http" && picked.Length == 0)
                                picked = part.Substring(eq + 1).Trim();
                        }
                    }
                    if (picked.Length > 0)
                    {
                        string spec = picked.Contains("://", StringComparison.Ordinal) ? picked : "http://" + picked;
                        if (Uri.TryCreate(spec, UriKind.Absolute, out var pu))
                            return new WebProxy(pu) { BypassProxyOnLocal = true };
                    }
                }
            }
        }
        catch { }
        return null;
    }

    private static HttpClient CreateClient(DownloadOptions o, int maxConn)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 12,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            UseCookies = false,
            MaxConnectionsPerServer = Math.Max(2, maxConn)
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
        else
        {
            var systemProxy = DetectSystemProxy();
            if (systemProxy != null)
            {
                handler.Proxy = systemProxy;
                handler.UseProxy = true;
            }
            else
            {
                // 不要沿用进程启动时缓存下来的默认代理（系统代理后来关掉了）。
                handler.UseProxy = false;
            }
        }

        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", o.UserAgent);
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "*/*");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Encoding", "identity");
        return client;
    }

    private static void ApplyHeaders(HttpRequestMessage req, DownloadOptions o)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(o.Referer))
        {
            req.Headers.TryAddWithoutValidation("Referer", o.Referer.Trim());
            seen.Add("Referer");
        }
        if (!string.IsNullOrWhiteSpace(o.Cookie))
        {
            string cookie = o.Cookie.Replace("\r", "").Replace("\n", "").Trim();
            req.Headers.TryAddWithoutValidation("Cookie", cookie);
            seen.Add("Cookie");
        }

        foreach (var raw in o.Headers)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            int colon = raw.IndexOf(':');
            if (colon <= 0) continue;
            string name = raw.Substring(0, colon).Trim();
            string value = raw.Substring(colon + 1).Trim();
            if (name.Length == 0 || value.Length == 0) continue;
            if (DangerousHeaders.Contains(name)) continue;
            if (name.Equals("Cookie", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(o.Cookie)) continue;
            if (!seen.Add(name)) continue;
            req.Headers.TryAddWithoutValidation(name, value);
        }

        // http://user:pass@host/... — HttpClient does not forward userinfo itself.
        if (Uri.TryCreate(o.Url, UriKind.Absolute, out var u) && !string.IsNullOrEmpty(u.UserInfo))
        {
            var bits = u.UserInfo.Split(':', 2);
            string user = Uri.UnescapeDataString(bits[0]);
            string pass = bits.Length > 1 ? Uri.UnescapeDataString(bits[1]) : "";
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + pass)));
        }
    }

    public async Task<ProbeInfo> ProbeAsync(string url, string proxy, IEnumerable<string> headers,
        string cookie, string referer, CancellationToken ct, string defaultUserAgent = "")
    {
        if (!IsHttp(url))
            return new ProbeInfo(false, 0, 0, false, url, "", "", "", "只支持 http/https 链接");

        var o = new DownloadOptions
        {
            Url = url, Proxy = proxy, Cookie = cookie, Referer = referer,
            Headers = headers.ToList(), Threads = 2, Retries = 0,
            UserAgent = string.IsNullOrWhiteSpace(defaultUserAgent)
                ? DownloadOptions.DefaultUserAgent : defaultUserAgent
        };

        using var client = CreateClient(o, 4);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(url));
            ApplyHeaders(req, o);
            req.Headers.Range = new RangeHeaderValue(0, 0);
            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

            int code = (int)resp.StatusCode;
            if (!resp.IsSuccessStatusCode && resp.StatusCode != HttpStatusCode.RequestedRangeNotSatisfiable)
                return new ProbeInfo(false, code, 0, false, url, "", "", "", "HTTP " + code);

            long size = 0;
            bool range = false;
            if (resp.StatusCode == HttpStatusCode.PartialContent)
            {
                range = true;
                var cr = resp.Content.Headers.ContentRange;
                if (cr?.Length is long len && len > 0) size = len;
                else if (cr?.To is long to) size = to + 1;
            }
            else if (resp.StatusCode == HttpStatusCode.OK)
            {
                size = resp.Content.Headers.ContentLength ?? 0;
            }
            else
            {
                // 416 on bytes=0-0 usually still exposes */total.
                var cr = resp.Content.Headers.ContentRange;
                if (cr?.Length is long len && len > 0) size = len;
                range = size > 0;
            }

            var cd = resp.Content.Headers.ContentDisposition;
            string name = cd?.FileNameStar ?? cd?.FileName ?? "";
            name = CleanFileName(name.Trim().Trim('"'));
            string contentType = resp.Content.Headers.ContentType?.MediaType ?? "";
            string finalUrl = resp.RequestMessage?.RequestUri?.ToString() ?? url;
            string etag = resp.Headers.ETag?.ToString() ?? "";

            return new ProbeInfo(true, code, size, range, finalUrl, name, contentType, etag, "");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ProbeInfo(false, 0, 0, false, url, "", "", "", "连接超时");
        }
        catch (Exception ex)
        {
            return new ProbeInfo(false, 0, 0, false, url, "", "", "",
                ex.InnerException?.Message ?? ex.Message);
        }
    }

    public async Task<DownloadResult> DownloadAsync(DownloadOptions o,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            if (!IsHttp(o.Url))
                return Fail("只支持 http/https 链接（FTP 与 DASH 请使用 lensing.exe 命令行）");

            string dir = string.IsNullOrWhiteSpace(o.Dir) ? Settings.DefaultDownloadDir() : o.Dir;
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

            if (!string.IsNullOrWhiteSpace(o.AudioUrl))
                return await DownloadPairAsync(o, dir, progress, ct, sw);

            if (IsHlsUrl(o.Url))
                return await DownloadHlsAsync(o, dir, progress, ct, sw);

            if (IsDashUrl(o.Url))
                return Fail("DASH（.mpd）暂由命令行 CLI 支持：lensing.exe <url>");

            ProbeInfo probe;
            using (var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                probeCts.CancelAfter(TimeSpan.FromSeconds(25));
                probe = await ProbeAsync(o.Url, o.Proxy, o.Headers, o.Cookie, o.Referer,
                    probeCts.Token, o.UserAgent);
            }
            if (!probe.Ok)
                return Fail("无法获取链接（" + probe.Error + "）");

            if (probe.ContentType.Contains("mpegurl", StringComparison.OrdinalIgnoreCase))
                return await DownloadHlsAsync(o, dir, progress, ct, sw);
            if (probe.ContentType.Contains("dash+xml", StringComparison.OrdinalIgnoreCase))
                return Fail("DASH（.mpd）暂由命令行 CLI 支持：lensing.exe <url>");

            string output = ChooseOutput(o, dir, probe.FileName, probe.ContentType, probe.FinalUrl);
            try
            {
                using var client = CreateClient(o, Math.Clamp(o.Threads, 1, 32) + 4);
                if (probe.Range && probe.Size > 0)
                    return await DownloadRangeAsync(o, client, probe, output, progress, ct, sw);
                return await DownloadWholeAsync(o, client, probe, output, progress, ct, sw);
            }
            finally
            {
                ReleaseOutput(output);
            }
        }
        catch (OperationCanceledException)
        {
            return new DownloadResult
            {
                Ok = false, Cancelled = true, ExitCode = 6, Error = "已取消",
                Seconds = sw.Elapsed.TotalSeconds
            };
        }
        catch (Exception ex)
        {
            return Fail(ex.InnerException?.Message ?? ex.Message, sw.Elapsed.TotalSeconds);
        }
    }

    private static DownloadResult Fail(string error, double seconds = 0) => new()
    {
        Ok = false, ExitCode = 1, Error = error, Seconds = seconds
    };

    private static string ChooseOutput(DownloadOptions o, string dir, string suggestedName,
        string contentType, string finalUrl)
    {
        if (!string.IsNullOrWhiteSpace(o.OutputPath))
        {
            string requested = o.OutputPath.Trim();
            string full = Path.IsPathRooted(requested)
                ? requested
                : Path.Combine(dir, Path.GetFileName(requested));
            string parent = Path.GetDirectoryName(full) ?? dir;
            if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
            string name = CleanFileName(Path.GetFileName(full));
            if (name.Length == 0) name = "download";
            if (Path.GetExtension(name).Length == 0) name += ExtensionFor(contentType);
            return ReserveOutput(Path.Combine(parent, name), o, ".lensing");
        }

        string baseName = CleanFileName(suggestedName);
        if (baseName.Length == 0) baseName = CleanFileName(Fmt.GuessName(finalUrl));
        if (baseName.Length == 0) baseName = "download";
        if (Path.GetExtension(baseName).Length == 0) baseName += ExtensionFor(contentType);
        return ReserveOutput(Path.Combine(dir, baseName), o, ".lensing");
    }

    // 正在写的输出路径。两个任务的文件名相同时，不能共用同一个分段目录。
    private static readonly object OutputLock = new();
    private static readonly HashSet<string> ActiveOutputs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>选定并占用输出路径，用完必须 ReleaseOutput。</summary>
    private static string ReserveOutput(string path, DownloadOptions o, string stateSuffix)
    {
        lock (OutputLock)
        {
            string stateDir = path + stateSuffix;
            bool reuse = o.Force || (Directory.Exists(stateDir) &&
                                     (o.ResumeOutput || LoadState(stateDir)?.Url == o.Url));
            if (reuse && ActiveOutputs.Add(path)) return path;
            string unique = UniquePath(path);
            ActiveOutputs.Add(unique);
            return unique;
        }
    }

    private static void ReleaseOutput(string path)
    {
        lock (OutputLock) ActiveOutputs.Remove(path);
    }

    private static bool OutputTaken(string path) =>
        ActiveOutputs.Contains(path) || File.Exists(path) || Directory.Exists(path) ||
        Directory.Exists(path + ".lensing") || Directory.Exists(path + ".lensing-hls") ||
        File.Exists(path + ".lensing");

    /// <summary>调用方必须持有 OutputLock。</summary>
    private static string UniquePath(string path)
    {
        if (!OutputTaken(path)) return path;

        string parent = Path.GetDirectoryName(path) ?? "";
        string stem = Path.GetFileNameWithoutExtension(path);
        string ext = Path.GetExtension(path);
        for (int i = 1; i < 1000; i++)
        {
            string candidate = Path.Combine(parent, stem + " (" + i.ToString(CultureInfo.InvariantCulture) + ")" + ext);
            if (!OutputTaken(candidate)) return candidate;
        }
        return Path.Combine(parent, stem + " (" + Guid.NewGuid().ToString("N") + ")" + ext);
    }

    public static string CleanFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        name = name.Replace('\\', '/');
        int slash = name.LastIndexOf('/');
        if (slash >= 0) name = name.Substring(slash + 1);
        name = name.Trim().Trim('.', ' ');

        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            if (c < 32 || c == 127) continue;
            sb.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c);
        }
        string cleaned = sb.ToString().Trim().Trim('.', ' ');
        if (cleaned.Length == 0) return "";

        string stem = Path.GetFileNameWithoutExtension(cleaned);
        string ext = Path.GetExtension(cleaned);
        // Windows 的设备名按第一个点之前的部分判断：NUL.tar.gz、CON.a.b 同样是保留名。
        string head = cleaned.Split('.')[0];
        if (ReservedNames.Contains(head, StringComparer.OrdinalIgnoreCase) ||
            ReservedNames.Contains(stem, StringComparer.OrdinalIgnoreCase))
            stem = "_" + stem;

        if (stem.Length + ext.Length > 180)
        {
            int keep = Math.Max(1, 180 - ext.Length);
            stem = stem.Substring(0, Math.Min(stem.Length, keep));
        }
        return stem + ext;
    }

    public static string ExtensionFor(string contentType)
    {
        string ct = (contentType ?? "").ToLowerInvariant();
        int semi = ct.IndexOf(';');
        if (semi >= 0) ct = ct.Substring(0, semi).Trim();
        return ct switch
        {
            "video/mp4" => ".mp4",
            "video/webm" => ".webm",
            "video/x-matroska" => ".mkv",
            "video/mp2t" => ".ts",
            "audio/mpeg" => ".mp3",
            "audio/mp4" => ".m4a",
            "audio/aac" => ".aac",
            "audio/ogg" => ".ogg",
            "application/pdf" => ".pdf",
            "application/zip" => ".zip",
            "application/x-7z-compressed" => ".7z",
            "application/x-rar-compressed" => ".rar",
            "application/json" => ".json",
            "application/vnd.android.package-archive" => ".apk",
            "application/x-msdownload" => ".exe",
            "application/octet-stream" => "",
            "text/plain" => ".txt",
            "text/html" => ".html",
            "image/png" => ".png",
            "image/jpeg" => ".jpg",
            "image/gif" => ".gif",
            "image/webp" => ".webp",
            _ => ""
        };
    }

    private sealed class DlState
    {
        public string Url { get; set; } = "";
        public string FinalUrl { get; set; } = "";
        public string ETag { get; set; } = "";
        public long Total { get; set; }
        public string Mode { get; set; } = "range";
        public List<PartState> Parts { get; set; } = new();
    }

    private sealed class PartState
    {
        public long Start { get; set; }
        public long End { get; set; }
        public string File { get; set; } = "";
        public long Length => End - Start + 1;
    }

    private static readonly JsonSerializerOptions StateJson = new() { WriteIndented = false };

    private static DlState? LoadState(string dir)
    {
        try
        {
            string file = Path.Combine(dir, "state.json");
            if (!File.Exists(file)) return null;
            return JsonSerializer.Deserialize<DlState>(File.ReadAllText(file, Encoding.UTF8), StateJson);
        }
        catch
        {
            return null;
        }
    }

    private static void SaveState(string dir, DlState state)
    {
        string file = Path.Combine(dir, "state.json");
        string tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(state, StateJson), new UTF8Encoding(false));
        File.Move(tmp, file, true);
    }

    private async Task<DownloadResult> DownloadRangeAsync(DownloadOptions o, HttpClient client,
        ProbeInfo probe, string output, IProgress<DownloadProgress>? progress,
        CancellationToken ct, Stopwatch sw)
    {
        string stateDir = output + ".lensing";
        DlState? state = LoadState(stateDir);
        bool sameETag = state != null && state.ETag.Length > 0 && state.ETag == probe.ETag;
        // 直链刷新后地址会变：强 ETag 与大小都一致就是同一个文件，保留已下载的分段。
        bool sameFile = state != null && (state.Url == o.Url
            ? sameETag || state.ETag.Length == 0 || probe.ETag.Length == 0
            : sameETag && !state.ETag.StartsWith("W/", StringComparison.Ordinal));
        bool compatible = sameFile && state!.Mode == "range" && state.Total == probe.Size &&
                          state.Parts.Count > 0;

        long total = probe.Size;
        int threads = Math.Clamp(o.Threads, 1, 32);

        if (!compatible)
        {
            if (Directory.Exists(stateDir))
                Directory.Delete(stateDir, true);
            Directory.CreateDirectory(stateDir);

            long chunk = o.ChunkKiB > 0 ? o.ChunkKiB * 1024L : 0;
            List<PartState> parts = new();
            if (chunk <= 0)
            {
                int want = Math.Max(1, threads * 4);
                chunk = Math.Max(256 * 1024L, total / Math.Max(1, want));
            }
            int count = (int)Math.Min(4096, (total + chunk - 1) / chunk);
            if (count < 1) count = 1;
            long span = (total + count - 1) / count;
            for (int i = 0; i < count; i++)
            {
                long start = i * span;
                if (start >= total) break;
                long end = Math.Min(total - 1, start + span - 1);
                parts.Add(new PartState
                {
                    Start = start,
                    End = end,
                    File = "part-" + i.ToString("000", CultureInfo.InvariantCulture) + ".bin"
                });
            }
            if (parts.Count == 0)
                return Fail("服务器没有返回有效大小");

            state = new DlState
            {
                Url = o.Url, FinalUrl = probe.FinalUrl, ETag = probe.ETag,
                Total = total, Mode = "range", Parts = parts
            };
            SaveState(stateDir, state);
        }
        else if (state!.Url != o.Url)
        {
            state.Url = o.Url;
            state.FinalUrl = probe.FinalUrl;
            SaveState(stateDir, state);
        }

        long done = 0;
        foreach (var part in state!.Parts)
        {
            string path = Path.Combine(stateDir, part.File);
            if (!File.Exists(path)) continue;
            long len = new FileInfo(path).Length;
            if (len > part.Length)
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
                    fs.SetLength(0);
                len = 0;
            }
            done += len;
        }

        var counter = new Counter(done);
        var limiter = new RateLimiter(o.LimitBytesPerSec);
        using var workCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var pump = new ProgressPump(progress, () => counter.Value, () => total, null);
        progress?.Report(new DownloadProgress { Done = done, Total = total, OutputPath = output });

        Exception? failure = null;
        int index = -1;
        var workers = new List<Task>();
        int workerCount = Math.Min(threads, state.Parts.Count);
        for (int i = 0; i < workerCount; i++)
        {
            workers.Add(Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        int p = Interlocked.Increment(ref index);
                        if (p >= state.Parts.Count) break;
                        await DownloadPartAsync(client, o, probe, stateDir, state.Parts[p],
                            workCts.Token, counter, limiter, pump);
                    }
                }
                catch (OperationCanceledException) when (workCts.IsCancellationRequested)
                {
                    // stopped by cancel or by another worker's failure
                }
                catch (Exception ex)
                {
                    Interlocked.CompareExchange(ref failure, ex, null);
                    workCts.Cancel();
                }
            }));
        }

        await Task.WhenAll(workers);
        ct.ThrowIfCancellationRequested();
        if (failure != null) throw failure;

        foreach (var part in state.Parts)
        {
            string path = Path.Combine(stateDir, part.File);
            if (!File.Exists(path) || new FileInfo(path).Length != part.Length)
                throw new IOException("分段数据不完整：" + part.File);
        }

        string tempOut = output + ".lensing-merge";
        string sha = "";
        string? mergeError = null;
        try
        {
            using var sha256 = SHA256.Create();
            using (var outFs = new FileStream(tempOut, FileMode.Create, FileAccess.Write, FileShare.None,
                       1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
                try
                {
                    foreach (var part in state.Parts)
                    {
                        ct.ThrowIfCancellationRequested();
                        using var fs = new FileStream(Path.Combine(stateDir, part.File), FileMode.Open,
                            FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
                        while (true)
                        {
                            int n = await fs.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
                            if (n <= 0) break;
                            sha256.TransformBlock(buffer, 0, n, null, 0);
                            await outFs.WriteAsync(buffer.AsMemory(0, n), ct);
                        }
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
                outFs.Flush(true);
            }
            sha256.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            sha = sha256.Hash != null ? Convert.ToHexString(sha256.Hash).ToLowerInvariant() : "";
            File.Move(tempOut, output, true);
        }
        catch (Exception ex)
        {
            try { File.Delete(tempOut); } catch { }
            if (ex is OperationCanceledException) throw;
            mergeError = ex.Message;
        }

        if (mergeError != null)
            return Fail("合并分段失败：" + mergeError);

        long size = new FileInfo(output).Length;
        try { Directory.Delete(stateDir, true); } catch { }
        pump.Dispose();
        progress?.Report(new DownloadProgress
        {
            Done = size, Total = size, Speed = 0, Eta = TimeSpan.Zero
        });
        return new DownloadResult
        {
            Ok = true, ExitCode = 0, OutputPath = output, Size = size, Sha256 = sha,
            Seconds = sw.Elapsed.TotalSeconds
        };
    }

    private static async Task DownloadPartAsync(HttpClient client, DownloadOptions o, ProbeInfo probe,
        string stateDir, PartState part, CancellationToken ct, Counter counter, RateLimiter limiter,
        ProgressPump pump)
    {
        string path = Path.Combine(stateDir, part.File);
        int attempt = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            long have = File.Exists(path) ? new FileInfo(path).Length : 0;
            if (have > part.Length)
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
                    fs.SetLength(0);
                have = 0;
            }
            if (have >= part.Length) return;
            long before = have;

            string currentUrl = o.Url;
            if (attempt > o.Retries && o.Mirrors.Count > 0)
            {
                int m = (attempt - o.Retries - 1) % o.Mirrors.Count;
                currentUrl = o.Mirrors[m];
            }

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(currentUrl));
                ApplyHeaders(req, o);
                req.Headers.Range = new RangeHeaderValue(part.Start + have, part.End);
                // ETag 来自主链接，镜像站的 ETag 通常不同，带上 If-Range 会让续传必然失败；
                // 弱 ETag（W/…）不能用于 If-Range（RFC 9110），也只有强 ETag 能证明字节未变。
                if (have > 0 && currentUrl == o.Url && probe.ETag.StartsWith("\"", StringComparison.Ordinal))
                {
                    try { req.Headers.IfRange = new RangeConditionHeaderValue(probe.ETag); }
                    catch { }
                }

                using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                {
                    if (have >= part.Length) return;
                    throw new IOException("服务器返回 416");
                }
                if (resp.StatusCode == HttpStatusCode.OK && part.Length < probe.Size)
                    throw new IOException("服务器忽略了分段 Range 请求");
                resp.EnsureSuccessStatusCode();

                if (resp.StatusCode == HttpStatusCode.OK && have > 0)
                {
                    // 整个文件只有一段，而服务器从头发送：从头写，不能接在旧数据后面。
                    counter.Add(-have);
                    have = 0;
                    before = 0;
                }
                var served = resp.Content.Headers.ContentRange;
                if (resp.StatusCode == HttpStatusCode.PartialContent && served != null &&
                    ((served.From is long from && from != part.Start + have) ||
                     (served.Length is long full && full != probe.Size)))
                    throw new IOException("服务器返回的分段范围或文件大小不符");

                long remaining = part.Length - have;
                using var fs = new FileStream(path, have > 0 ? FileMode.Append : FileMode.Create,
                    FileAccess.Write, FileShare.Read, 64 * 1024, FileOptions.Asynchronous);
                using var stream = await resp.Content.ReadAsStreamAsync(ct);
                var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
                try
                {
                    while (remaining > 0)
                    {
                        int want = (int)Math.Min(limiter.ReadSize(buffer.Length), remaining);
                        int n = await stream.ReadAsync(buffer.AsMemory(0, want), ct);
                        if (n <= 0) break;
                        await limiter.WaitAsync(n, ct);
                        await fs.WriteAsync(buffer.AsMemory(0, n), ct);
                        counter.Add(n);
                        remaining -= n;
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
                await fs.FlushAsync(ct);
                if (remaining <= 0) return;
                // 交给下面的重试逻辑，保证有退避、有次数上限。
                throw new IOException("连接提前结束");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                long now = File.Exists(path) ? new FileInfo(path).Length : 0;
                attempt = now > before ? 1 : attempt + 1;
                if (attempt > o.Retries + o.Mirrors.Count + 1)
                    throw new IOException("分段下载失败（" + ex.Message + "）", ex);
                await Task.Delay(Math.Min(8000, 400 * Math.Max(1, attempt)), ct);
            }
        }
    }

    private async Task<DownloadResult> DownloadWholeAsync(DownloadOptions o, HttpClient client,
        ProbeInfo probe, string output, IProgress<DownloadProgress>? progress,
        CancellationToken ct, Stopwatch sw)
    {
        string stateDir = output + ".lensing";
        if (Directory.Exists(stateDir))
            Directory.Delete(stateDir, true);
        Directory.CreateDirectory(stateDir);
        string part = Path.Combine(stateDir, "whole.bin");
        var counter = new Counter(0);
        var limiter = new RateLimiter(o.LimitBytesPerSec);

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(o.Url));
            ApplyHeaders(req, o);
            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();

            long total = resp.Content.Headers.ContentLength ?? probe.Size;
            using var pump = new ProgressPump(progress, () => counter.Value, () => total, null);
            progress?.Report(new DownloadProgress { Done = 0, Total = total, OutputPath = output });
            using (var fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.Read,
                       128 * 1024, FileOptions.Asynchronous))
            using (var stream = await resp.Content.ReadAsStreamAsync(ct))
            {
                var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
                try
                {
                    while (true)
                    {
                        int n = await stream.ReadAsync(
                            buffer.AsMemory(0, limiter.ReadSize(buffer.Length)), ct);
                        if (n <= 0) break;
                        await limiter.WaitAsync(n, ct);
                        await fs.WriteAsync(buffer.AsMemory(0, n), ct);
                        counter.Add(n);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
                await fs.FlushAsync(ct);
            }

            string sha = HashFile(part, ct);
            File.Move(part, output, true);
            long size = new FileInfo(output).Length;
            try { Directory.Delete(stateDir, true); } catch { }
            return new DownloadResult
            {
                Ok = true, ExitCode = 0, OutputPath = output, Size = size, Sha256 = sha,
                Seconds = sw.Elapsed.TotalSeconds
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new IOException(ex.Message, ex);
        }
    }

    public static string HashFile(string path, CancellationToken ct = default)
    {
        using var sha = SHA256.Create();
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            1 << 20, FileOptions.SequentialScan);
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int n = fs.Read(buffer, 0, buffer.Length);
                if (n <= 0) break;
                sha.TransformBlock(buffer, 0, n, null, 0);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return sha.Hash != null ? Convert.ToHexString(sha.Hash).ToLowerInvariant() : "";
    }

    private sealed class Counter
    {
        private long _value;
        public Counter(long initial) => _value = initial;
        public long Value => Interlocked.Read(ref _value);
        public void Add(long n) => Interlocked.Add(ref _value, n);
    }

    private sealed class RateLimiter
    {
        private readonly long _bytesPerSec;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly object _gate = new();
        private double _due;

        public RateLimiter(long bytesPerSec) => _bytesPerSec = bytesPerSec;

        /// <summary>限速越低单次读得越少，避免一次等待太久导致服务器断开连接。</summary>
        public int ReadSize(int max) =>
            _bytesPerSec <= 0 ? max : (int)Math.Clamp(_bytesPerSec / 16, 1024, max);

        public async ValueTask WaitAsync(int n, CancellationToken ct)
        {
            if (_bytesPerSec <= 0) return;
            double delay;
            lock (_gate)
            {
                // 空闲或慢速期间攒下的额度最多留 0.5 秒，避免之后突发超速。
                double now = _clock.Elapsed.TotalSeconds;
                _due = Math.Max(_due, now - 0.5) + n / (double)_bytesPerSec;
                delay = _due - now;
            }
            if (delay > 0.02)
                await Task.Delay(TimeSpan.FromSeconds(delay), ct);
        }
    }

    private sealed class ProgressPump : IDisposable
    {
        private readonly IProgress<DownloadProgress>? _sink;
        private readonly Func<long> _done;
        private readonly Func<long> _total;
        private readonly Func<double?>? _fraction;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;
        private int _disposed;

        public ProgressPump(IProgress<DownloadProgress>? sink, Func<long> done, Func<long> total,
            Func<double?>? fraction)
        {
            _sink = sink;
            _done = done;
            _total = total;
            _fraction = fraction;
            _loop = Task.Run(LoopAsync);
        }

        private async Task LoopAsync()
        {
            long lastDone = _done();
            var clock = Stopwatch.StartNew();
            double lastT = 0;
            while (!_cts.IsCancellationRequested)
            {
                try { await Task.Delay(350, _cts.Token); }
                catch { break; }

                long cur = _done();
                long total = _total();
                double now = clock.Elapsed.TotalSeconds;
                double dt = Math.Max(0.001, now - lastT);
                double speed = Math.Max(0, (cur - lastDone) / dt);
                lastDone = cur;
                lastT = now;
                double eta = speed > 1 && total > cur ? (total - cur) / speed : 0;
                try
                {
                    _sink?.Report(new DownloadProgress
                    {
                        Done = cur, Total = total, Speed = speed,
                        Eta = TimeSpan.FromSeconds(eta), Fraction = _fraction?.Invoke()
                    });
                }
                catch { }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _cts.Cancel();
            try { _loop.Wait(700); } catch { }
            _cts.Dispose();
        }
    }
}
