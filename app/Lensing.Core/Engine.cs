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
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Lensing.App;

public sealed class DownloadOptions
{
    public string Url { get; set; } = "";
    public string OutputPath { get; set; } = "";
    public string Dir { get; set; } = "";
    public int Threads { get; set; } = DownloadLimits.DefaultThreads;
    public int ChunkKiB { get; set; }
    public int Retries { get; set; } = 5;
    /// <summary>HTTP/2 多 TCP 池：-1 = auto 自适应（默认）；0/1 = 关闭（单连接多路复用）；2..16 = 显式指定池大小（受线程数/分片数约束）。仅对协商为 HTTP/2 的 HTTPS 主源生效。</summary>
    public int Http2PoolSize { get; set; } = -1;
    /// <summary>HTTP/2 初始流接收窗口（KiB，默认 1024 = 1 MiB；只对 HTTP/2 连接生效，HTTP/1.1 忽略）。</summary>
    public int Http2StreamWindowKiB { get; set; } = 1024;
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
    /// <summary>下载完成后把非 MP4 媒体文件（.ts/.mkv/…）用 ffmpeg 无损换封装为 MP4。</summary>
    public bool AutoFinalizeMedia { get; set; }
    /// <summary>--user 提供的 HTTP 认证（Basic/Digest/NTLM）。</summary>
    public string AuthUser { get; set; } = "";
    public string AuthPass { get; set; } = "";
    /// <summary>自适应连接：从 ThreadsMin 起步，按吞吐增长到 ThreadsMax（0 = 关闭）。</summary>
    public int ThreadsMin { get; set; }
    public int ThreadsMax { get; set; }
    /// <summary>输出冲突时自动加 " (n)"（否则按 EnforceExistsConflict 报错）。</summary>
    public bool AutoRename { get; set; }
    /// <summary>命令行语义：目标文件已存在且不可续传时报 "already exists" 错误（退出码 2）。</summary>
    public bool EnforceExistsConflict { get; set; }
    /// <summary>引擎在下载过程中产生的提示行（计划/续传/镜像统计等），由命令行逐条打印。</summary>
    public List<string> Notes { get; } = new();
    public Action<string>? OnEvent { get; set; }
    public static string DefaultUserAgent => "Lensing/" + CoreEnv.Version + " (Windows)";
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
    /// <summary>自动收尾时显式指定的 MP4 目标路径（HLS 显式 -o *.mp4 时用）；空则按同目录同名 .mp4。</summary>
    public string FinalizeTarget { get; set; } = "";
}

public sealed record ProbeInfo(
    bool Ok, int Status, long Size, bool Range, string FinalUrl,
    string FileName, string ContentType, string ETag, string Error,
    string LastModified = "", int HttpMajor = 1);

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

    /// <summary>等响应头/读响应体的空闲超时：这么久没有任何数据就当作连接卡死（可用 LENSING_STALL_TIMEOUT 覆盖秒数，测试用）。</summary>
    private static readonly TimeSpan StallTimeout = ReadStallTimeout();

    private static TimeSpan ReadStallTimeout()
    {
        string? raw = Environment.GetEnvironmentVariable("LENSING_STALL_TIMEOUT");
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double sec) && sec >= 0.2 && sec <= 600)
            return TimeSpan.FromSeconds(sec);
        return TimeSpan.FromSeconds(30);
    }

    /// <summary>4xx（408/429 除外）等不该重试的 HTTP 错误：直接失败，不浪费退避时间。</summary>
    private sealed class FatalHttpException : IOException
    {
        public FatalHttpException(string message) : base(message) { }
    }

    /// <summary>429 / 503：可重试，并带上服务器给的 Retry-After。</summary>
    private sealed class RetryAfterException : IOException
    {
        public TimeSpan? RetryAfter { get; }
        public RetryAfterException(string message, TimeSpan? retryAfter) : base(message) { RetryAfter = retryAfter; }
    }

    /// <summary>下载过程中远端文件发生变化（ETag 不符或 If-Range 被拒）：立即整轮中止，绝不把新旧字节拼在一起。</summary>
    private sealed class RemoteChangedException : IOException
    {
        public RemoteChangedException(string message) : base(message) { }
    }

    /// <summary>本地磁盘写入失败：不是网络抖动，重试连接没有意义，直接失败。</summary>
    private sealed class DiskWriteException : IOException
    {
        public DiskWriteException(string message, Exception inner) : base(message, inner) { }
    }

    private static TimeSpan? ParseRetryAfter(HttpResponseMessage resp)
    {
        var ra = resp.Headers.RetryAfter;
        if (ra == null) return null;
        if (ra.Delta is TimeSpan delta) return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        if (ra.Date is DateTimeOffset when)
        {
            TimeSpan diff = when - DateTimeOffset.UtcNow;
            return diff < TimeSpan.Zero ? TimeSpan.Zero : diff;
        }
        return null;
    }

    /// <summary>带空闲超时的异步等待/读取：watchdog 每次调用都重置计时；超时且不是用户取消时抛 IOException（可重试）。</summary>
    private static async Task<T> StallAsync<T>(CancellationTokenSource watchdog, CancellationToken ct,
        Func<CancellationToken, Task<T>> op, string what)
    {
        watchdog.CancelAfter(StallTimeout);
        try
        {
            return await op(watchdog.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException(what + "（" + StallTimeout.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture) + " 秒没有数据）");
        }
    }

    private static async Task<T> StallAsync<T>(CancellationTokenSource watchdog, CancellationToken ct,
        Func<CancellationToken, ValueTask<T>> op, string what)
    {
        watchdog.CancelAfter(StallTimeout);
        try
        {
            return await op(watchdog.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException(what + "（" + StallTimeout.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture) + " 秒没有数据）");
        }
    }

    public static bool IsHttp(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) &&
        (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);

    public static bool IsFtp(string url) =>
        url.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase) ||
        url.StartsWith("ftps://", StringComparison.OrdinalIgnoreCase);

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
    /// <summary>把 NO_PROXY（逗号分隔）或 Windows ProxyOverride（分号分隔）转成 WebProxy.BypassList 正则数组。
    /// BypassList 正则匹配完整 URI 且非锚定，因此每条用 "://" 锚定协议分隔并以路径边界收尾，防止误伤相似后缀域名。</summary>
    internal static string[] BuildProxyBypassList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<string>();
        var list = new List<string>();
        foreach (var piece in raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string s = piece.Trim().Trim('"');
            if (s.Length == 0) continue;
            if (s == "*") { list.Add(".*"); continue; }
            if (string.Equals(s, "<local>", StringComparison.OrdinalIgnoreCase)) continue;
            if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) s = s[7..];
            else if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) s = s[8..];
            int at = s.LastIndexOf('@');
            if (at >= 0) s = s[(at + 1)..];

            string host = s, port = "";
            if (s.StartsWith('['))
            {
                int close = s.IndexOf(']');
                if (close > 0)
                {
                    host = s.Substring(0, close + 1);
                    if (close + 1 < s.Length && s[close + 1] == ':') port = s.Substring(close + 2);
                }
            }
            else
            {
                int colon = s.LastIndexOf(':');
                if (colon > 0 && s.IndexOf(':') == colon)
                {
                    host = s.Substring(0, colon);
                    port = s.Substring(colon + 1);
                }
            }
            host = host.Trim();
            if (host.Length == 0) continue;

            bool subdomains = host.StartsWith("*.") || host.StartsWith('.');
            if (host.StartsWith("*.")) host = host[2..];
            else if (host.StartsWith('.')) host = host[1..];
            if (host.Length == 0) continue;

            string hostRegex;
            if (host.StartsWith('[') && host.EndsWith(']'))
                hostRegex = Regex.Escape(host);
            else if (IPAddress.TryParse(host, out _))
                hostRegex = Regex.Escape(host);
            else
                hostRegex = (subdomains ? "(?:[^/:]*\\.)?" : "") + Regex.Escape(host);

            string pat = "://(?:[^/@]*@)?" + hostRegex;
            if (port.Length > 0 && port.All(char.IsDigit)) pat += ":" + port;
            else pat += "(?::\\d+)?";
            pat += "(?=[/?#]|$)";
            list.Add(pat);
        }
        return list.ToArray();
    }

    internal static IWebProxy? DetectSystemProxy()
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
                {
                    string? np = Environment.GetEnvironmentVariable("NO_PROXY")
                        ?? Environment.GetEnvironmentVariable("no_proxy");
                    return new WebProxy(envUri, true, BuildProxyBypassList(np));
                }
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
                        {
                            string ov = (key.GetValue("ProxyOverride") as string ?? "").Trim();
                            return new WebProxy(pu, true, BuildProxyBypassList(ov));
                        }
                    }
                }
            }
        }
        catch { }
        return null;
    }

    /// <summary>仅供测试进程内注入 SslOptions（如按 Thumbprint 匹配自签测试证书）；生产运行为 null 无影响。</summary>
    internal static Action<SocketsHttpHandler>? OnCreateHandlerForTests { get; set; }

    internal const long Http2AutoPoolMinBytes = 16L * 1024 * 1024;

    /// <summary>仅供测试注入目标盘可用空间；生产为 null 时读 DriveInfo.AvailableFreeSpace。</summary>
    internal static Func<string, long>? FreeSpaceProbeForTests { get; set; }

    internal static bool IsMergeSpaceInsufficient(long freeBytes, long neededBytes) =>
        freeBytes >= 0 && neededBytes > 0 && freeBytes < neededBytes;

    private static long TryGetMergeFreeBytes(string dir)
    {
        try
        {
            if (FreeSpaceProbeForTests != null) return FreeSpaceProbeForTests(dir);
            string? rootPath = Path.GetPathRoot(Path.GetFullPath(dir));
            if (string.IsNullOrEmpty(rootPath)) return -1;
            return new DriveInfo(rootPath).AvailableFreeSpace;
        }
        catch { return -1; }
    }

    /// <summary>自适应加路判定：上次刚加过路则要求窗口吞吐较上一窗口提升 >=12% 才继续加，否则停止盲目加路。</summary>
    internal static bool ShouldGrowAdaptiveConnections(double currentSpeedBps, double prevWindowSpeedBps,
        bool grewLastTick, int activeWorkers, int maxWorkers, int remainingParts)
    {
        if (remainingParts <= 0 || activeWorkers >= maxWorkers || currentSpeedBps <= 0) return false;
        if (!grewLastTick) return true;
        return currentSpeedBps >= prevWindowSpeedBps * 1.12;
    }

    internal static int ResolveHttp2WindowBytes(int windowKiB)
    {
        int kib = Math.Clamp(windowKiB, 64, 32768);
        kib = (kib / 16) * 16; // 16 KiB 对齐（SETTINGS_INITIAL_WINDOW_SIZE 粒度）
        if (kib < 64) kib = 64;
        return kib * 1024;
    }

    /// <summary>决定主源 HTTP/2 池实际使用的 HttpClient 个数（1 = 单客户端多路复用）。只有 HTTP/2 才允许 >1。</summary>
    internal static int ResolveHttp2PoolSize(int configuredPoolSize, int httpMajor, string primaryUrl,
        long totalBytes, int threads, int partsCount, long limitBytesPerSec)
    {
        if (httpMajor != 2 || partsCount <= 0 || string.IsNullOrWhiteSpace(primaryUrl)) return 1;
        if (configuredPoolSize >= 0 && configuredPoolSize <= 1) return 1;
        if (configuredPoolSize >= 2)
        {
            // 显式指定：只受线程数、实际分片数与硬上限 16 约束，不再套 auto 的文件大小/限速软限制。
            int k = Math.Min(configuredPoolSize, Math.Min(16, Math.Max(1, threads)));
            k = Math.Min(k, partsCount);
            return k < 2 ? 1 : k;
        }
        // auto：中大文件、线程 >=4、用户未开整体限速、剩余分片 >=4 时启用，默认 K=clamp(threads/2,2,4)（最多 4 条 TCP）。
        if (threads < 4 || limitBytesPerSec > 0 || totalBytes < Http2AutoPoolMinBytes || partsCount < 4)
            return 1;
        return Math.Clamp(threads / 2, 2, 4);
    }

    private static int ReadHttp2PoolConfig(int optionValue)
    {
        string? env = Environment.GetEnvironmentVariable("LENSING_HTTP2_POOL");
        if (string.IsNullOrWhiteSpace(env)) return optionValue;
        string m = env.Trim().ToLowerInvariant();
        if (m == "auto") return -1;
        if (m == "off") return 0;
        if (m == "force") return 8;
        if (int.TryParse(m, out int v)) return v;
        return optionValue;
    }

    private sealed class ClientListGuard : IDisposable
    {
        private readonly List<HttpClient> _clients;
        private int _done;
        public ClientListGuard(List<HttpClient> clients) => _clients = clients;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0) return;
            foreach (var c in _clients) { try { c.Dispose(); } catch { } }
        }
    }

    private static HttpClient CreateClient(DownloadOptions o, int maxConn, bool includeAuth = true, bool manualRedirect = false)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = !manualRedirect,
            MaxAutomaticRedirections = 12,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            UseCookies = false,
            MaxConnectionsPerServer = Math.Max(2, maxConn),
            // 单个 handler 固定走一条 HTTP/2 连接多路复用；要多 TCP 由上层 K 个独立 handler 的池精确控制。
            EnableMultipleHttp2Connections = false,
            InitialHttp2StreamWindowSize = ResolveHttp2WindowBytes(o.Http2StreamWindowKiB)
        };
        if (includeAuth && !string.IsNullOrEmpty(o.AuthUser))
        {
            var cred = new NetworkCredential(o.AuthUser, o.AuthPass ?? "");
            if (manualRedirect && Uri.TryCreate(o.Url, UriKind.Absolute, out var originUri))
            {
                // 手动跳转模式下用 CredentialCache 把凭据绑定到原始源站 URI：
                // 保留 401 Basic/Digest/NTLM 质询能力，同时绝不把凭据发给跨域跳转目标。
                var cc = new CredentialCache();
                foreach (string scheme in new[] { "Basic", "Digest", "NTLM", "Negotiate" })
                    cc.Add(originUri, scheme, cred);
                handler.Credentials = cc;
                handler.PreAuthenticate = false;
            }
            else
            {
                handler.Credentials = cred;
                handler.PreAuthenticate = true;
            }
        }

        string proxy = (o.Proxy ?? "").Trim();
        if (proxy.Length > 0)
        {
            string spec = proxy.Contains("://", StringComparison.Ordinal) ? proxy : "http://" + proxy;
            // .NET 的 WebProxy 只认 socks5://；socks5h 在这里按 socks5 处理（域名交给代理解析）。
            if (spec.StartsWith("socks5h://", StringComparison.OrdinalIgnoreCase))
                spec = "socks5://" + spec.Substring(10);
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

        OnCreateHandlerForTests?.Invoke(handler);
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", o.UserAgent);
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "*/*");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Encoding", "identity");
        return client;
    }

    private static bool SameHostAsOrigin(Uri target, string originUrl) =>
        target != null && Uri.TryCreate(originUrl, UriKind.Absolute, out var origin) &&
        string.Equals(target.Host, origin.Host, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 手动安全跟随 301/302/303/307/308（最多 10 跳、只许 http/https 协议）：
    /// - 手动 Cookie / Authorization（含自定义头与 URL userinfo）只发往与原始 URL 同主机的地址，跨域自动剥离；
    /// - 各跳 Set-Cookie 由共享 CookieContainer 按 RFC 域/路径规则收集与携带（跨域也不会带出原域 Cookie）；
    /// - 保留初始请求里的 Range 与 If-Range 头（分片直连最终 URL 与分段续传都需要）。
    /// </summary>
    private static async Task<HttpResponseMessage> SendWithRedirectsAsync(HttpClient client,
        HttpRequestMessage initialReq, DownloadOptions o, CookieContainer? jar, bool credentials, CancellationToken ct)
    {
        jar ??= new CookieContainer();
        Uri currentUri = initialReq.RequestUri ?? new Uri(o.Url);
        for (int hop = 0; hop < 10; hop++)
        {
            var hopReq = new HttpRequestMessage(HttpMethod.Get, currentUri);
            bool sendCreds = credentials && SameHostAsOrigin(currentUri, o.Url);
            ApplyHeaders(hopReq, o, sendCreds);
            if (initialReq.Headers.Range != null)
                hopReq.Headers.TryAddWithoutValidation("Range", initialReq.Headers.Range.ToString());
            if (initialReq.Headers.TryGetValues("If-Range", out var irValues))
                hopReq.Headers.TryAddWithoutValidation("If-Range", irValues);

            string jarCookie = jar.GetCookieHeader(currentUri) ?? "";
            if (jarCookie.Length > 0)
            {
                string existingCookie = "";
                if (hopReq.Headers.TryGetValues("Cookie", out var exValues))
                    existingCookie = string.Join("; ", exValues).Trim();
                string merged = existingCookie.Length > 0 ? existingCookie + "; " + jarCookie : jarCookie;
                hopReq.Headers.Remove("Cookie");
                hopReq.Headers.TryAddWithoutValidation("Cookie", merged);
            }

            HttpResponseMessage resp;
            try
            {
                resp = await client.SendAsync(hopReq, HttpCompletionOption.ResponseHeadersRead, ct);
            }
            catch
            {
                hopReq.Dispose();
                throw;
            }

            if (resp.Headers.TryGetValues("Set-Cookie", out var setCookies))
            {
                foreach (string sc in setCookies)
                {
                    try { jar.SetCookies(currentUri, sc); }
                    catch (CookieException) { }
                }
            }

            int code = (int)resp.StatusCode;
            bool isRedirect = code == 301 || code == 302 || code == 303 || code == 307 || code == 308;
            if (!isRedirect)
                return resp; // 交给调用方处理状态码/范围/ETag；调用方负责 Dispose

            var loc = resp.Headers.Location;
            if (loc == null)
                return resp;
            Uri nextUri = loc.IsAbsoluteUri ? loc : new Uri(currentUri, loc);
            resp.Dispose();
            hopReq.Dispose();
            if (!string.Equals(nextUri.Scheme, "http", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(nextUri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
                throw new HttpRequestException("已拒绝跳转到非 HTTP/HTTPS 协议地址");
            currentUri = nextUri;
        }
        throw new HttpRequestException("重定向次数超过上限（10 次）");
    }

    /// <param name="credentials">false 用于镜像站等第三方地址：不带 Cookie / Authorization / 主链接 URL 里的账号密码。</param>
    private static void ApplyHeaders(HttpRequestMessage req, DownloadOptions o, bool credentials = true)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(o.Referer))
        {
            req.Headers.TryAddWithoutValidation("Referer", o.Referer.Trim());
            seen.Add("Referer");
        }
        if (credentials && !string.IsNullOrWhiteSpace(o.Cookie))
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
            if (!credentials && (name.Equals("Cookie", StringComparison.OrdinalIgnoreCase) ||
                                 name.Equals("Authorization", StringComparison.OrdinalIgnoreCase) ||
                                 name.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase)))
                continue;
            if (name.Equals("Cookie", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(o.Cookie)) continue;
            if (!seen.Add(name)) continue;
            req.Headers.TryAddWithoutValidation(name, value);
        }

        // http://user:pass@host/... — HttpClient does not forward userinfo itself.
        if (credentials && Uri.TryCreate(o.Url, UriKind.Absolute, out var u) && !string.IsNullOrEmpty(u.UserInfo))
        {
            var bits = u.UserInfo.Split(':', 2);
            string user = Uri.UnescapeDataString(bits[0]);
            string pass = bits.Length > 1 ? Uri.UnescapeDataString(bits[1]) : "";
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + pass)));
        }

        // HTTPS 上通过 ALPN 协商 HTTP/2（服务器只支持 1.1 时自动回退）；明文 http 保持 HTTP/1.1。
        if (req.RequestUri != null && req.RequestUri.Scheme == Uri.UriSchemeHttps)
        {
            req.Version = HttpVersion.Version20;
            req.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
        }
    }

    /// <summary>不少服务器在 Content-Disposition 里直接塞原始 UTF-8 字节（HTTP 头按 Latin-1 读成乱码）；这里尝试还原。</summary>
    private static string FixHeaderEncoding(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;
        foreach (char c in name) if (c > 0xFF) return name;
        try
        {
            string fixedText = Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(name));
            if (fixedText != name && !fixedText.Contains('\uFFFD')) return fixedText;
        }
        catch { }
        return name;
    }

    public async Task<ProbeInfo> ProbeAsync(string url, string proxy, IEnumerable<string> headers,
        string cookie, string referer, CancellationToken ct, string defaultUserAgent = "",
        string authUser = "", string authPass = "", bool credentials = true, CookieContainer? jar = null)
    {
        if (!IsHttp(url))
            return new ProbeInfo(false, 0, 0, false, url, "", "", "", "只支持 http/https 链接");

        var o = new DownloadOptions
        {
            Url = url, Proxy = proxy, Cookie = credentials ? cookie : "", Referer = referer,
            Headers = headers.ToList(), Threads = 2, Retries = 0,
            AuthUser = credentials ? authUser : "", AuthPass = credentials ? authPass : "",
            UserAgent = string.IsNullOrWhiteSpace(defaultUserAgent)
                ? DownloadOptions.DefaultUserAgent : defaultUserAgent
        };

        using var client = CreateClient(o, 4, manualRedirect: true);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(url));
            ApplyHeaders(req, o, credentials);
            req.Headers.Range = new RangeHeaderValue(0, 0);
            using var resp = await SendWithRedirectsAsync(client, req, o, jar, credentials, timeout.Token);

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
                var cr = resp.Content.Headers.ContentRange;
                if (cr?.From == 0 && cr.To == 0 && cr.Length is long totalLen && totalLen > 0 &&
                    resp.Content.Headers.ContentLength == 1)
                {
                    // 有的站点（如 ModelScope）对 Range: bytes=0-0 回 200 + Content-Range + 1 字节：按支持分段处理。
                    size = totalLen;
                    range = true;
                }
                else
                {
                    size = resp.Content.Headers.ContentLength ?? 0;
                }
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
            name = CleanFileName(FixHeaderEncoding(name.Trim().Trim('"')));
            string contentType = resp.Content.Headers.ContentType?.MediaType ?? "";
            string finalUrl = resp.RequestMessage?.RequestUri?.ToString() ?? url;
            string etag = resp.Headers.ETag?.ToString() ?? "";
            string lastModified = resp.Content.Headers.LastModified?.ToString("R") ?? "";

            return new ProbeInfo(true, code, size, range, finalUrl, name, contentType, etag, "", lastModified, resp.Version.Major);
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
            string dir = string.IsNullOrWhiteSpace(o.Dir) ? Settings.DefaultDownloadDir() : o.Dir;
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            if (o.LimitBytesPerSec > 0)
                Note(o, "Limit: " + (o.LimitBytesPerSec / 1024) + " KiB/s");

            if (IsFtp(o.Url))
                return await DownloadFtpAsync(o, dir, progress, ct, sw);

            if (!IsHttp(o.Url))
                return Fail("只支持 http/https/ftp/ftps 链接");

            if (!string.IsNullOrWhiteSpace(o.AudioUrl))
                return await FinalizeMediaAsync(o, await DownloadPairAsync(o, dir, progress, ct, sw), ct);

            if (IsHlsUrl(o.Url))
                return await FinalizeMediaAsync(o, await DownloadHlsAsync(o, dir, progress, ct, sw), ct);

            if (IsDashUrl(o.Url))
                return await FinalizeMediaAsync(o, await DownloadDashAsync(o, dir, progress, ct, sw), ct);

            var cookieJar = new CookieContainer();
            ProbeInfo probe;
            using (var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                probeCts.CancelAfter(TimeSpan.FromSeconds(25));
                probe = await ProbeAsync(o.Url, o.Proxy, o.Headers, o.Cookie, o.Referer,
                    probeCts.Token, o.UserAgent, o.AuthUser, o.AuthPass, jar: cookieJar);
                // 服务器短暂 503/429（例如刚断开上一轮并发连接）时稍等再探测，避免直接失败。
                for (int i = 0; i < 4 && !probe.Ok && (probe.Status == 0 || probe.Status == 429 || probe.Status >= 500); i++)
                {
                    await Task.Delay(500 * (i + 1), ct);
                    probe = await ProbeAsync(o.Url, o.Proxy, o.Headers, o.Cookie, o.Referer,
                        probeCts.Token, o.UserAgent, o.AuthUser, o.AuthPass, jar: cookieJar);
                }
            }
            if (!probe.Ok)
                return Fail("无法获取链接（" + probe.Error + "）", 0, 5);

            if (probe.ContentType.Contains("mpegurl", StringComparison.OrdinalIgnoreCase))
                return await FinalizeMediaAsync(o, await DownloadHlsAsync(o, dir, progress, ct, sw), ct);
            if (probe.ContentType.Contains("dash+xml", StringComparison.OrdinalIgnoreCase))
                return await FinalizeMediaAsync(o, await DownloadDashAsync(o, dir, progress, ct, sw), ct);

            o.Mirrors = await ValidateMirrorsAsync(o, probe, ct);
            string output = ChooseOutput(o, dir, probe.FileName, probe.ContentType, probe.FinalUrl);
            try
            {
                using var client = CreateClient(o, Math.Clamp(o.Threads, DownloadLimits.MinThreads, DownloadLimits.MaxThreads) + 4, manualRedirect: true);
                if (probe.Range && probe.Size > 0)
                    return await FinalizeMediaAsync(o, await DownloadRangeAsync(o, client, probe, output, progress, ct, sw, cookieJar), ct);
                Note(o, "ranges not supported or size unknown; Fallback: using one connection (retries " + Math.Max(0, o.Retries) + "x, no byte-level resume)");
                return await FinalizeMediaAsync(o, await DownloadWholeAsync(o, client, probe, output, progress, ct, sw, cookieJar), ct);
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
                Ok = false, Cancelled = true, ExitCode = 130, Error = "已取消",
                Seconds = sw.Elapsed.TotalSeconds
            };
        }
        catch (OutputConflictException)
        {
            return Fail("output file already exists (use --force to overwrite)", sw.Elapsed.TotalSeconds, 2);
        }
        catch (ServerBusyException ex)
        {
            int current = Math.Max(DownloadLimits.MinThreads,
                Math.Min(o.Threads, Math.Max(1, ex.ActiveWorkers)));
            if (current > DownloadLimits.MinThreads)
            {
                int next = Math.Max(DownloadLimits.MinThreads, current / 2);
                string note = "Server refused concurrent connections (" + Shorten(ex.Reason, 80) +
                              "); retrying with " + next + " connection" + (next == 1 ? "" : "s");
                Note(o, note);
                // 临时改线程数做递归重试后恢复原选项（不污染调用方的 Threads/ThreadsMin/ThreadsMax），
                // 且 Seconds 用外层 stopwatch 的累计时长，避免只统计最后一轮导致平均速度虚高。
                int savedThreads = o.Threads, savedMin = o.ThreadsMin, savedMax = o.ThreadsMax;
                o.Threads = next;
                o.ThreadsMin = 0;
                o.ThreadsMax = 0;
                try
                {
                    await Task.Delay(300, ct);
                    var retried = await DownloadAsync(o, progress, ct);
                    retried.Seconds = sw.Elapsed.TotalSeconds;
                    if (retried.Ok)
                        retried.Note = string.IsNullOrWhiteSpace(retried.Note) ? note : note + "; " + retried.Note;
                    return retried;
                }
                catch (OperationCanceledException)
                {
                    return new DownloadResult
                    {
                        Ok = false, Cancelled = true, ExitCode = 130, Error = "已取消",
                        Seconds = sw.Elapsed.TotalSeconds
                    };
                }
                finally
                {
                    o.Threads = savedThreads;
                    o.ThreadsMin = savedMin;
                    o.ThreadsMax = savedMax;
                }
            }
            return Fail(ex.Message, sw.Elapsed.TotalSeconds, 5);
        }
        catch (RemoteChangedException ex)
        {
            return Fail(ex.Message, sw.Elapsed.TotalSeconds, 2);
        }
        catch (Exception ex)
        {
            string msg = DescribeRequestError(ex);
            bool net = ex is HttpRequestException || ex is IOException || ex is System.Net.Sockets.SocketException;
            return Fail(msg, sw.Elapsed.TotalSeconds, net ? 5 : 1);
        }
    }

    // 媒体自动收尾（--finalize-mp4 / 设置「媒体文件自动转为 MP4」）：这些容器可无损换封装到 MP4。
    private static readonly HashSet<string> FinalizeMediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ts", ".m2ts", ".m4s", ".mkv", ".flv", ".mov", ".webm", ".avi", ".wmv", ".mpg", ".mpeg", ".3gp"
    };

    private async Task<DownloadResult> FinalizeMediaAsync(DownloadOptions o, DownloadResult result,
        CancellationToken ct)
    {
        if (!o.AutoFinalizeMedia || !result.Ok || result.Cancelled) return result;
        string input = result.OutputPath;
        if (string.IsNullOrWhiteSpace(input) || !File.Exists(input)) return result;
        if (!FinalizeMediaExtensions.Contains(Path.GetExtension(input))) return result;
        string? ffmpeg = FindFfmpeg();
        if (ffmpeg == null) return AddNote(result, "MP4 remux skipped: ffmpeg not found");

        string dir = Path.GetDirectoryName(input) ?? "";
        string stem = Path.GetFileNameWithoutExtension(input);
        string target = string.IsNullOrWhiteSpace(result.FinalizeTarget)
            ? Path.Combine(dir, stem + ".mp4")
            : result.FinalizeTarget;
        if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(input), StringComparison.OrdinalIgnoreCase))
            return result;
        if (File.Exists(target))
        {
            if (o.Force)
            {
                try { File.Delete(target); } catch { }
            }
            else
            {
                string unique = Path.Combine(dir, stem + " (" + Guid.NewGuid().ToString("N").Substring(0, 6) + ").mp4");
                for (int i = 1; i < 10000; i++)
                {
                    string candidate = Path.Combine(dir, stem + " (" + i + ").mp4");
                    if (!File.Exists(candidate) && !Directory.Exists(candidate)) { unique = candidate; break; }
                }
                target = unique;
            }
        }
        string tmp = target + ".lensing-remux.mp4";
        try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        bool ok;
        string err;
        try
        {
            var run = await RunProcessAsync(ffmpeg, new[]
            {
                "-hide_banner", "-loglevel", "error", "-y",
                "-i", input,
                "-map", "0", "-c", "copy", "-movflags", "+faststart",
                tmp
            }, ct);
            ok = run.Ok;
            err = run.Error;
        }
        catch (OperationCanceledException)
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
        catch (Exception ex)
        {
            ok = false;
            err = ex.Message;
        }
        if (!ok || !File.Exists(tmp) || new FileInfo(tmp).Length == 0)
        {
            try { File.Delete(tmp); } catch { }
            return AddNote(result, "MP4 remux failed: " + Shorten(
                string.IsNullOrWhiteSpace(err) ? "ffmpeg failed" : err, 160));
        }
        File.Move(tmp, target, true);
        long size = new FileInfo(target).Length;
        string sha = HashFile(target, ct);
        try { File.Delete(input); } catch { }
        result.OutputPath = target;
        result.Size = size;
        result.Sha256 = sha;
        return AddNote(result, "Remuxed to MP4: " + Path.GetFileName(target));
    }

    private sealed class ServerBusyException : IOException
    {
        public string Reason { get; }
        public int ActiveWorkers { get; set; }
        public ServerBusyException(string message, Exception? inner, string reason) : base(message, inner)
        {
            Reason = reason.Length > 0 ? reason : "server busy";
        }
    }

    /// <summary>把异常链（外层 → 内层）拼成可读消息；503/429 附带限流/并发提示。</summary>
    private static string DescribeRequestError(Exception ex)
    {
        var parts = new List<string>();
        for (Exception? e = ex; e != null; e = e.InnerException)
        {
            string m = (e.Message ?? "").Trim();
            if (m.Length > 0 && !parts.Contains(m)) parts.Add(m);
        }
        string text = string.Join("：", parts);
        bool busy = text.Contains(" 503", StringComparison.Ordinal) ||
                    text.Contains(" 429", StringComparison.Ordinal) ||
                    text.StartsWith("HTTP 503", StringComparison.Ordinal) ||
                    text.StartsWith("HTTP 429", StringComparison.Ordinal);
        if (busy)
            text += "（服务器暂时不可用或限制了请求频率/并发连接；可稍后重试或减少连接数）";
        return text.Length > 0 ? text : "未知网络错误";
    }

    /// <summary>失败是否可能由“服务器限制并发连接/限流/主动断开”引起（可尝试减少连接数重试）。</summary>
    private static bool IsConcurrencyRejected(Exception ex)
    {
        string[] hints =
        {
            "response ended prematurely", "transport connection", "forcibly closed",
            "connection reset", "unexpected eof", "连接提前结束", "连接被重置", "远程主机强迫关闭"
        };
        for (Exception? e = ex; e != null; e = e.InnerException)
        {
            if (e is DiskWriteException or FatalHttpException or RemoteChangedException or ServerBusyException)
                continue;
            if (e is RetryAfterException) return true;
            // 只把“对端主动重置/中止连接或响应提前结束”算作可能的并发拒绝；
            // DNS 失败、端口拒连、网络不可达等普通网络故障不触发降并发。断流时详细原因常在内层 HttpIOException 上，所以逐层匹配。
            if (e is System.Net.Sockets.SocketException se &&
                (se.SocketErrorCode == System.Net.Sockets.SocketError.ConnectionReset ||
                 se.SocketErrorCode == System.Net.Sockets.SocketError.ConnectionAborted))
                return true;
            string m = e.Message ?? "";
            if (m.Contains(" 503", StringComparison.Ordinal) || m.Contains(" 429", StringComparison.Ordinal))
                return true;
            foreach (string hint in hints)
            {
                if (m.Contains(hint, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        return false;
    }

    private static DownloadResult AddNote(DownloadResult result, string note)
    {
        result.Note = string.IsNullOrWhiteSpace(result.Note) ? note : result.Note + "; " + note;
        return result;
    }

    private static DownloadResult Fail(string error, double seconds = 0, int exitCode = 1) => new()
    {
        Ok = false, ExitCode = exitCode, Error = error, Seconds = seconds
    };

    /// <summary>引擎过程提示：记进 Notes（命令行在结束时逐条打印），也可实时回调。</summary>
    private static void Note(DownloadOptions o, string message)
    {
        o.Notes.Add(message);
        try { o.OnEvent?.Invoke(message); } catch { }
    }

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

    private sealed class OutputConflictException : Exception { }

    // 正在写的输出路径。两个任务的文件名相同时，不能共用同一个分段目录。
    // 进程内用字典、跨进程用 %TEMP%\Lensing-locks 下的占位锁文件（DeleteOnClose，进程被杀自动释放）。
    private static readonly object OutputLock = new();
    private static readonly HashSet<string> ActiveOutputs = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, FileStream> OutputLocks = new(StringComparer.OrdinalIgnoreCase);

    private static string LockFileFor(string path)
    {
        string dir = Path.Combine(Path.GetTempPath(), "Lensing-locks");
        try { Directory.CreateDirectory(dir); } catch { }
        string key = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant())));
        return Path.Combine(dir, key + ".lock");
    }

    private static bool TryLockOutput(string path)
    {
        if (ActiveOutputs.Contains(path)) return false;
        try
        {
            var fs = new FileStream(LockFileFor(path), FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.None, 1, FileOptions.DeleteOnClose);
            ActiveOutputs.Add(path);
            OutputLocks[path] = fs;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>选定并占用输出路径，用完必须 ReleaseOutput。</summary>
    private static string ReserveOutput(string path, DownloadOptions o, string stateSuffix)
    {
        lock (OutputLock)
        {
            string stateDir = path + stateSuffix;
            bool reuse = o.Force || (Directory.Exists(stateDir) &&
                                     (o.ResumeOutput || LoadState(stateDir)?.Url == o.Url));
            if (reuse && TryLockOutput(path)) return path;
            if (o.EnforceExistsConflict && !o.AutoRename &&
                (ActiveOutputs.Contains(path) || File.Exists(path) || Directory.Exists(path)))
                throw new OutputConflictException();
            return UniquePath(path);
        }
    }

    private static void ReleaseOutput(string path)
    {
        lock (OutputLock)
        {
            ActiveOutputs.Remove(path);
            if (OutputLocks.TryGetValue(path, out var fs))
            {
                OutputLocks.Remove(path);
                try { fs.Dispose(); } catch { }
            }
        }
    }

    private static bool OutputTaken(string path) =>
        ActiveOutputs.Contains(path) || File.Exists(path) || Directory.Exists(path) ||
        Directory.Exists(path + ".lensing") || Directory.Exists(path + ".lensing-hls") ||
        Directory.Exists(path + ".lensing-dash") || Directory.Exists(path + ".lensing-pair") ||
        File.Exists(path + ".lensing");

    /// <summary>调用方必须持有 OutputLock；成功返回的路径已占位（ReleaseOutput 释放）。</summary>
    private static string UniquePath(string path)
    {
        if (!OutputTaken(path) && TryLockOutput(path)) return path;

        string parent = Path.GetDirectoryName(path) ?? "";
        string stem = Path.GetFileNameWithoutExtension(path);
        string ext = Path.GetExtension(path);
        for (int i = 1; i < 1000; i++)
        {
            string candidate = Path.Combine(parent, stem + " (" + i.ToString(CultureInfo.InvariantCulture) + ")" + ext);
            if (!OutputTaken(candidate) && TryLockOutput(candidate)) return candidate;
        }
        string tail = Path.Combine(parent, stem + " (" + Guid.NewGuid().ToString("N") + ")" + ext);
        TryLockOutput(tail);
        return tail;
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
        public string LastModified { get; set; } = "";
        public long Total { get; set; }
        public string Mode { get; set; } = "range";
        public List<PartState> Parts { get; set; } = new();
    }

    private sealed class PartState
    {
        private long _end;
        private long _downloaded;
        public long Start { get; set; }
        public long End { get => Interlocked.Read(ref _end); set => Interlocked.Exchange(ref _end, value); }
        public string File { get; set; } = "";
        public long Length => End - Start + 1;
        // 当前分片文件已落盘的字节数（仅运行时跟踪用，不写入 state.json）。
        [JsonIgnore]
        public long Downloaded { get => Interlocked.Read(ref _downloaded); set => Interlocked.Exchange(ref _downloaded, value); }
        // 分片游标/边界/完成标记的互斥锁（锁内只做整数运算，绝不做 await）。
        [JsonIgnore]
        public object Sync { get; } = new();
        // 已下完或已结束内层写入（在 Sync 锁内读写），防止收尾/Flush/Dispose 窗口被误窃。
        [JsonIgnore]
        public bool Finished { get; set; }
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

    private static bool IsStrongETag(string? etag) =>
        etag != null && etag.Length >= 2 && etag[0] == '"' && etag[^1] == '"';

    /// <summary>镜像抽检的取样区间：头、中、尾各 64 KiB（小文件直接整文件比对）。</summary>
    private static List<(long From, long To)> SampleRanges(long size)
    {
        var ranges = new List<(long, long)>();
        if (size <= 0) return ranges;
        long sample = Math.Min(64 * 1024, size);
        if (size <= sample * 3)
        {
            ranges.Add((0, size - 1));
            return ranges;
        }
        ranges.Add((0, sample - 1));
        long mid = Math.Max(0, size / 2 - sample / 2);
        ranges.Add((mid, mid + sample - 1));
        ranges.Add((size - sample, size - 1));
        return ranges;
    }

    private static async Task<string?> FetchRangeHashAsync(HttpClient client, DownloadOptions o,
        string url, long from, long to, CancellationToken ct, bool credentials = true, CookieContainer? jar = null)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(url));
            ApplyHeaders(req, o, credentials);
            req.Headers.Range = new RangeHeaderValue(from, to);
            using var resp = await SendWithRedirectsAsync(client, req, o, jar, credentials, timeout.Token);
            if (resp.StatusCode != HttpStatusCode.PartialContent) return null;
            long expect = to - from + 1;
            using var stream = await resp.Content.ReadAsStreamAsync(timeout.Token);
            using var sha = SHA256.Create();
            var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            long total = 0;
            try
            {
                while (total < expect)
                {
                    int n = await stream.ReadAsync(
                        buffer.AsMemory(0, (int)Math.Min(buffer.Length, expect - total)), timeout.Token);
                    if (n <= 0) break;
                    sha.TransformBlock(buffer, 0, n, null, 0);
                    total += n;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
            if (total != expect) return null;
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return sha.Hash != null ? Convert.ToHexString(sha.Hash).ToLowerInvariant() : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 无匹配强校验器时的安全续传兜底：从已下非空分片的已下前缀里最多抽 8 个区间（每段最多 64 KiB），
    /// 与主站当前字节逐一做 SHA-256 比对。全部一致且本地确有已下字节才复用；任何取样失败都视为不可复用。
    /// </summary>
    private static async Task<bool> VerifyPartialBySamplingAsync(HttpClient client, DownloadOptions o,
        DlState state, string stateDir, CancellationToken ct, string? sampleUrl = null, CookieContainer? jar = null)
    {
        var candidates = new List<(PartState Part, long Length)>();
        long totalLocal = 0;
        foreach (var p in state.Parts)
        {
            string path = Path.Combine(stateDir, p.File);
            long len = File.Exists(path) ? new FileInfo(path).Length : 0;
            long valid = Math.Min(len, p.Length);
            if (valid > 0)
            {
                candidates.Add((p, valid));
                totalLocal += valid;
            }
        }
        if (totalLocal == 0 || candidates.Count == 0) return false;

        int sampleCount = Math.Min(8, candidates.Count);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(30));
        for (int i = 0; i < sampleCount; i++)
        {
            // 均匀覆盖首尾与中间分片，不只验第一片，降低坏分片漏检概率。
            int idx = sampleCount == 1 ? 0 : (int)Math.Round(i * (candidates.Count - 1) / (double)(sampleCount - 1));
            var (part, valid) = candidates[idx];
            long sampleLen = Math.Min(64 * 1024, valid);
            long localOffset = Math.Max(0, (valid - sampleLen) / 2);
            long remoteFrom = part.Start + localOffset;
            long remoteTo = remoteFrom + sampleLen - 1;

            string? remoteHash = await FetchRangeHashAsync(client, o, sampleUrl ?? o.Url, remoteFrom, remoteTo,
                budget.Token, credentials: true, jar: jar);
            if (remoteHash == null) return false;

            string localHash;
            try
            {
                string path = Path.Combine(stateDir, part.File);
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                    64 * 1024, FileOptions.SequentialScan);
                fs.Seek(localOffset, SeekOrigin.Begin);
                using var sha = SHA256.Create();
                byte[] buffer = new byte[sampleLen];
                int read = 0;
                while (read < buffer.Length)
                {
                    int n = await fs.ReadAsync(buffer.AsMemory(read, buffer.Length - read), budget.Token);
                    if (n <= 0) break;
                    read += n;
                }
                if (read != buffer.Length) return false;
                sha.TransformBlock(buffer, 0, read, null, 0);
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                localHash = sha.Hash != null ? Convert.ToHexString(sha.Hash).ToLowerInvariant() : "";
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return false;
            }
            if (!string.Equals(localHash, remoteHash, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    /// <summary>
    /// 镜像预检：必须支持 Range、文件大小与主链接一致，并且内容确实相同
    /// （强 ETag 一致，或头/中/尾抽样字节的哈希与主链接一致），否则跳过并在 Notes 里说明。
    /// 只比大小会把同尺寸的另一个文件当镜像，拼出坏成品。
    /// </summary>
    private async Task<List<string>> ValidateMirrorsAsync(DownloadOptions o, ProbeInfo primary,
        CancellationToken ct)
    {
        var valid = new List<string>();
        if (o.Mirrors.Count == 0) return valid;
        if (!primary.Range || primary.Size <= 0)
        {
            Note(o, "Note: mirrors ignored (server has no range support or size)");
            return valid;
        }
        // 主链接用带凭据的客户端取样本；镜像一律用匿名客户端（不带 Cookie / Authorization / --user 凭据）。
        using var primaryClient = CreateClient(o, 3);
        using var mirrorClient = CreateClient(o, 3, includeAuth: false);
        var samples = SampleRanges(primary.Size);
        var primaryHashes = new Dictionary<(long From, long To), string?>();
        foreach (string m in o.Mirrors)
        {
            if (!IsHttp(m))
            {
                Note(o, "Mirror skipped (invalid URL): " + m);
                continue;
            }
            ProbeInfo mp;
            try
            {
                using var mc = CancellationTokenSource.CreateLinkedTokenSource(ct);
                mc.CancelAfter(TimeSpan.FromSeconds(20));
                mp = await ProbeAsync(m, o.Proxy, o.Headers, "", o.Referer, mc.Token, o.UserAgent,
                    "", "", credentials: false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Note(o, "Mirror skipped (timeout): " + m);
                continue;
            }
            catch (Exception ex)
            {
                Note(o, "Mirror skipped (" + ex.Message + "): " + m);
                continue;
            }
            if (!mp.Ok) { Note(o, "Mirror skipped (unreachable): " + m); continue; }
            if (!mp.Range || mp.Size <= 0) { Note(o, "Mirror skipped (no range support): " + m); continue; }
            if (mp.Size != primary.Size) { Note(o, "Mirror skipped (size mismatch): " + m); continue; }

            bool contentOk = IsStrongETag(primary.ETag) && IsStrongETag(mp.ETag) &&
                             mp.ETag == primary.ETag;
            if (!contentOk)
            {
                string why = "";
                contentOk = true;
                foreach (var r in samples)
                {
                    if (!primaryHashes.TryGetValue(r, out var ph))
                    {
                        ph = await FetchRangeHashAsync(primaryClient, o, o.Url, r.From, r.To, ct);
                        primaryHashes[r] = ph;
                    }
                    if (ph == null) { contentOk = false; why = "content check failed (primary sample)"; break; }
                    string? mh = await FetchRangeHashAsync(mirrorClient, o, m, r.From, r.To, ct, credentials: false);
                    if (mh == null) { contentOk = false; why = "content check failed"; break; }
                    if (mh != ph) { contentOk = false; why = "content mismatch"; break; }
                }
                if (!contentOk)
                {
                    Note(o, "Mirror skipped (" + why + "): " + m);
                    continue;
                }
            }
            Note(o, "Mirror: " + m);
            valid.Add(m);
        }
        return valid;
    }

    private async Task<DownloadResult> DownloadRangeAsync(DownloadOptions o, HttpClient client,
        ProbeInfo probe, string output, IProgress<DownloadProgress>? progress,
        CancellationToken ct, Stopwatch sw, CookieContainer? cookieJar = null)
    {
        string stateDir = output + ".lensing";
        DlState? state = LoadState(stateDir);
        bool strongETagBoth = state != null && IsStrongETag(state.ETag) && IsStrongETag(probe.ETag);
        bool strongETagSame = strongETagBoth && state!.ETag == probe.ETag;
        bool lastModifiedBoth = state != null && state.LastModified.Length > 0 && probe.LastModified.Length > 0;
        bool lastModifiedSame = lastModifiedBoth && state!.LastModified == probe.LastModified;
        bool sameFile;
        if (state == null)
        {
            sameFile = false;
        }
        else if (state.Url == o.Url)
        {
            // 同一个地址：强 ETag 相等，或者（没有强 ETag 时）Last-Modified 相等，才允许续传。
            // 两者都没有就无法证明远端没换过文件，宁可从零重下，绝不把新旧字节拼在一起。
            sameFile = strongETagSame || (!strongETagBoth && lastModifiedSame);
        }
        else
        {
            // 直链刷新后地址会变：只有强 ETag 相等（且非弱 ETag）或 Last-Modified 相等时才算同一个文件。
            sameFile = strongETagSame || (!strongETagBoth && lastModifiedSame);
        }
        bool compatible = !o.Force && sameFile && state!.Mode == "range" && state.Total == probe.Size &&
                          state.Parts.Count > 0;

        // 同一个地址的校验值变了（强 ETag 或 Last-Modified）且没有 --force：拒绝续传，否则会拼出坏文件。
        if (!o.Force && state != null && state.Url == o.Url && state.Total > 0 &&
            ((strongETagBoth && !strongETagSame) ||
             (!strongETagBoth && lastModifiedBoth && !lastModifiedSame)))
        {
            return new DownloadResult
            {
                Ok = false, ExitCode = 2,
                Error = "remote file changed since the partial download (ETag/Last-Modified mismatch); use --force to restart",
                Seconds = sw.Elapsed.TotalSeconds
            };
        }

        string partBaseUrl = (!string.IsNullOrWhiteSpace(probe.FinalUrl) && IsHttp(probe.FinalUrl)) ? probe.FinalUrl : o.Url;

        // 无匹配的强 ETag / Last-Modified（例如只有弱 ETag、或完全无校验头）时不直接清空已下分片：
        // 先抽样与服务器当前字节比对，一致才续用，不一致再清空重下。-f 强制重下不走抽样复用。
        if (!compatible && !o.Force && state != null && state.Mode == "range" &&
            state.Total == probe.Size && state.Parts.Count > 0)
        {
            if (await VerifyPartialBySamplingAsync(client, o, state, stateDir, ct, partBaseUrl, cookieJar))
            {
                compatible = true;
                state.Url = o.Url;
                state.FinalUrl = probe.FinalUrl;
                state.ETag = probe.ETag;
                state.LastModified = probe.LastModified;
                SaveState(stateDir, state);
                Note(o, "Note: partial data verified by byte sampling; reusing partial files");
            }
        }

        long total = probe.Size;
        int threads = Math.Clamp(o.Threads, DownloadLimits.MinThreads, DownloadLimits.MaxThreads);
        int threadsMax = o.ThreadsMax > 0
            ? Math.Clamp(o.ThreadsMax, DownloadLimits.MinThreads, DownloadLimits.MaxThreads)
            : threads;
        bool adaptiveRequested = o.ThreadsMin > 0 && threadsMax > o.ThreadsMin;
        // min == max（或只有 min）时按固定的 ThreadsMin 起步，不回落到 -t 默认值。
        int startWorkers = o.ThreadsMin > 0 && threadsMax >= o.ThreadsMin
            ? Math.Clamp(o.ThreadsMin, DownloadLimits.MinThreads, threadsMax)
            : threads;

        if (!compatible)
        {
            if (o.Force && state != null)
                Note(o, "Note: --force specified, discarding existing partial data");
            else if (state != null && state.Url == o.Url && state.Total == probe.Size && !o.Force)
                Note(o, "Note: existing partial data not reused (no matching ETag/Last-Modified validator)");
            if (Directory.Exists(stateDir))
                Directory.Delete(stateDir, true);
            Directory.CreateDirectory(stateDir);

            long chunk = o.ChunkKiB > 0 ? o.ChunkKiB * 1024L : 0;
            List<PartState> parts = new();
            if (chunk <= 0)
            {
                int want = Math.Max(1, Math.Max(threads, threadsMax) * 4);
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
                LastModified = probe.LastModified,
                Total = total, Mode = "range", Parts = parts
            };
            SaveState(stateDir, state);
            Note(o, "Plan: " + parts.Count + " chunks x " + Fmt.Bytes(span) + ", " + startWorkers +
                    " connections" + (o.ChunkKiB > 0 ? "" : " (auto)"));
        }
        else if (state!.Url != o.Url)
        {
            state.Url = o.Url;
            state.FinalUrl = probe.FinalUrl;
            if (probe.LastModified.Length > 0) state.LastModified = probe.LastModified;
            if (probe.ETag.Length > 0) state.ETag = probe.ETag;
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

        if (compatible)
            Note(o, "Resume: " + done + "/" + total + " bytes already downloaded");

        var counter = new Counter(done);
        var limiter = new RateLimiter(o.LimitBytesPerSec);
        using var workCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var pump = new ProgressPump(progress, () => counter.Value, () => total, null);
        progress?.Report(new DownloadProgress { Done = done, Total = total, OutputPath = output });

        Exception? failure = null;
        var partList = state.Parts;
        // 工作队列：每个分片一个索引。保留原有“出队后队列见底则对半预切”的动态细分（仅多连接场景），
        // 并支持空闲 worker 工作窃取：队列空了但其它连接仍抱着慢片在爬时，从慢片当前已下进度之后的剩余区间
        // 切出后半段给空闲 worker 下载（独立新分片文件、互不重写同一片字节）。
        // 清理磁盘上不在当前分片表里的孤儿 part-*.bin（上次崩溃时未写入 state.json 的新拆/窃取文件），
        // 保证任何磁盘文件都精确属于分片表中的一个确定区间。
        var knownPartFiles = new HashSet<string>(partList.Select(x => x.File), StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string stray in Directory.GetFiles(stateDir, "part-*.bin"))
            {
                if (!knownPartFiles.Contains(Path.GetFileName(stray)))
                {
                    try { File.Delete(stray); } catch { }
                }
            }
        }
        catch { }

        string NewPartFileName() =>
            "part-" + partList.Count.ToString("0000", CultureInfo.InvariantCulture) + "-" +
            Guid.NewGuid().ToString("N").Substring(0, 8) + ".bin";

        var work = new Queue<int>();
        for (int i = 0; i < partList.Count; i++)
        {
            string fp = Path.Combine(stateDir, partList[i].File);
            long haveLen = File.Exists(fp) ? new FileInfo(fp).Length : 0;
            partList[i].Downloaded = Math.Min(haveLen, partList[i].Length);
            if (haveLen < partList[i].Length) work.Enqueue(i);
        }
        var workLock = new object();
        var activeParts = new HashSet<PartState>(); // 仅由 workLock 保护：当前正被某个 worker 下载的分片
        var workers = new List<Task>();
        var listLock = new object();
        var stats = new SourceStats(partBaseUrl, o.Mirrors);
        int started = 0;
        int splits = 0;
        int steals = 0;
        int initialParts = Math.Max(1, partList.Count);
        long initialSpanBytes = Math.Max(1L, total / initialParts);
        int maxWorkers = Math.Min(threadsMax, initialParts);
        int target = Math.Min(startWorkers, initialParts);
        if (work.Count > 0) target = Math.Min(target, work.Count);
        bool adaptive = adaptiveRequested && initialParts > 1;
        bool dynamicSplit = Environment.GetEnvironmentVariable("LENSING_NO_DYNAMIC_SPLIT") != "1";
        // -t 1 且非自适应时绝不自拆（零并行收益纯制造碎片）；自适应起步 1 连接但可增长到多路时允许拆。
        bool allowParallelSplit = dynamicSplit && (threads > 1 || adaptive);
        // 工作窃取的最小可切剩余字节：避免把小块切得稀碎，同时对 1 MiB 级分片也能对半分担。
        long minStealRemaining = Math.Max(256 * 1024L, Math.Min(8 * 1024 * 1024L, initialSpanBytes / 8));
        int maxExtraSteals = Math.Max(16, initialParts * 2);
        int idleGraceMs = ReadEnvInt("LENSING_IDLE_GRACE_MS", 1000, 50, 30000);

        // HTTP/2 可控多 TCP 池：前 N 个 worker 固定各自绑定池中的一个 HttpClient（各自独立 handler 池化 1 条 h2 连接），
        // 镜像与 HLS/DASH/FTP 路径完全不受影响；poolSize == 1 时 worker 用的就是原来的唯一 client，行为与旧版完全一致。
        int h2PoolSize = ResolveHttp2PoolSize(ReadHttp2PoolConfig(o.Http2PoolSize), probe.HttpMajor, partBaseUrl,
            total, adaptive ? Math.Max(threads, threadsMax) : threads, work.Count, o.LimitBytesPerSec);
        var primaryClients = new List<HttpClient> { client };
        var extraPrimaryClients = new List<HttpClient>();
        using var poolGuard = new ClientListGuard(extraPrimaryClients);
        if (h2PoolSize > 1)
        {
            int poolMaxConn = Math.Clamp(o.Threads, DownloadLimits.MinThreads, DownloadLimits.MaxThreads) + 4;
            for (int i = 1; i < h2PoolSize; i++)
            {
                var pc = CreateClient(o, poolMaxConn, includeAuth: true, manualRedirect: true);
                extraPrimaryClients.Add(pc);
                primaryClients.Add(pc);
            }
            Note(o, "HTTP/2 pool: " + primaryClients.Count + " TCP connections (stream window " +
                    (ResolveHttp2WindowBytes(o.Http2StreamWindowKiB) / 1024) + " KiB)");
        }

        // SaveState 移出 workLock：先在锁内做独立快照（避免序列化时其它线程改 List），再在专用保存锁里落盘并节流。
        var stateSaveLock = new object();
        long lastStateSaveMs = 0;
        void SavePartitionSnapshot(bool force)
        {
            DlState snap;
            lock (workLock)
            {
                long nowMs = Environment.TickCount64;
                if (!force && nowMs - lastStateSaveMs < 1000) return;
                lastStateSaveMs = nowMs;
                snap = new DlState
                {
                    Url = state.Url, FinalUrl = state.FinalUrl, ETag = state.ETag, LastModified = state.LastModified,
                    Total = state.Total, Mode = state.Mode,
                    Parts = partList.Select(p => new PartState
                    {
                        Start = p.Start, End = p.End, File = p.File, Downloaded = p.Downloaded
                    }).ToList()
                };
            }
            try
            {
                lock (stateSaveLock) SaveState(stateDir, snap);
            }
            catch
            {
                // 中途快照失败不影响正在下载的数据；下次快照或完成时的最终落盘会再写。
            }
        }

        // 慢连接看门狗：只在分片模式下启用；用户主动限速（LimitBytesPerSec>0）时关闭，绝不和限速器对着干。
        bool wdEnabled = !string.Equals(Environment.GetEnvironmentVariable("LENSING_SLOW_WATCHDOG"), "0", StringComparison.Ordinal);
        SlowConnWatchdog? slowWatchdog = wdEnabled && o.LimitBytesPerSec <= 0 ? new SlowConnWatchdog() : null;
        using var wdCts = CancellationTokenSource.CreateLinkedTokenSource(workCts.Token);

        // 镜像请求不用主客户端：主客户端带 --user 的凭据，不应该被带到镜像站。
        using var mirrorClient = o.Mirrors.Count > 0 && !string.IsNullOrEmpty(o.AuthUser)
            ? CreateClient(o, Math.Clamp(o.Threads, DownloadLimits.MinThreads, DownloadLimits.MaxThreads) + 4, includeAuth: false)
            : null;
        void Spawn()
        {
            int workerId = Interlocked.Increment(ref started);
            var task = Task.Run(async () =>
            {
                HttpClient workerPrimaryClient = primaryClients[(workerId - 1) % primaryClients.Count];
                try
                {
                    while (true)
                    {
                        workCts.Token.ThrowIfCancellationRequested();
                        int p = -1;
                        PartState? part = null;
                        bool layoutChanged = false;
                        bool noMoreWork = false;
                        long idleSince = Environment.TickCount64;

                        // 取一件活：要么从队列领分片，要么作为空闲 worker 从在途慢片切一块尾巴回来。
                        while (true)
                        {
                            lock (workLock)
                            {
                                if (work.Count > 0)
                                {
                                    p = work.Dequeue();
                                    part = partList[p];
                                    string pf = Path.Combine(stateDir, part.File);
                                    long haveLen = File.Exists(pf) ? new FileInfo(pf).Length : 0;
                                    haveLen = Math.Min(haveLen, part.Length);
                                    part.Downloaded = haveLen;
                                    long remaining = part.Length - haveLen;
                                    if (allowParallelSplit && work.Count == 0 && remaining >= 1024 * 1024 &&
                                        partList.Count < 4096)
                                    {
                                        long mid = part.Start + haveLen + remaining / 2;
                                        partList.Add(new PartState
                                        {
                                            Start = mid,
                                            End = part.End,
                                            File = NewPartFileName()
                                        });
                                        part.End = mid - 1;
                                        work.Enqueue(partList.Count - 1);
                                        splits++;
                                        layoutChanged = true;
                                    }
                                }
                                else if (activeParts.Count == 0)
                                {
                                    // 队列空且没有任何在途分片 -> 全部完成，立即收工。
                                    noMoreWork = true;
                                }
                                else if (allowParallelSplit && steals < maxExtraSteals && partList.Count < 4096)
                                {
                                    // 找一个剩余未下字节最多的在途分片，把它的后半段切给当前空闲 worker。
                                    // 先在 Sync 锁内一致读取候选剩余量挑最大者（不持有多个 Sync 锁）。
                                    PartState? victim = null;
                                    long bestRem = 0;
                                    foreach (var ap in activeParts)
                                    {
                                        long rem;
                                        lock (ap.Sync)
                                        {
                                            if (ap.Finished) continue;
                                            rem = ap.Length - ap.Downloaded;
                                        }
                                        if (rem >= minStealRemaining && rem > bestRem)
                                        {
                                            bestRem = rem;
                                            victim = ap;
                                        }
                                    }
                                    if (victim != null)
                                    {
                                        // 与写 worker 在同一把 victim.Sync 锁内做游标快照与收缩：绝不切到已预留/已落盘区间。
                                        lock (victim.Sync)
                                        {
                                            if (!victim.Finished)
                                            {
                                                long curDownloaded = victim.Downloaded;
                                                long oldEnd = victim.End;
                                                long remNow = (oldEnd - victim.Start + 1) - curDownloaded;
                                                if (remNow >= minStealRemaining)
                                                {
                                                    long mid = victim.Start + curDownloaded + remNow / 2;
                                                    var tail = new PartState
                                                    {
                                                        Start = mid,
                                                        End = oldEnd,
                                                        File = NewPartFileName()
                                                    };
                                                    victim.End = mid - 1;
                                                    partList.Add(tail);
                                                    steals++;
                                                    layoutChanged = true;
                                                    p = partList.Count - 1;
                                                    part = tail;
                                                    part.Downloaded = 0;
                                                }
                                            }
                                        }
                                    }
                                }
                            }

                            if (noMoreWork) return;
                            if (part != null) break;
                            // 队列暂时空但还没有值得窃取的块：短暂轮询一小段宽限期，超时就收工退出。
                            if (Environment.TickCount64 - idleSince >= idleGraceMs) return;
                            await Task.Delay(80, workCts.Token);
                        }

                        // Write-Ahead：布局变化必须先落盘 state.json（含新分片条目），再让 worker 创建/写入新分片文件；
                        // 反序会让崩溃时磁盘上留下 state.json 未记录的孤儿 part 文件。布局变更频率低且有次数上限，不走节流跳过。
                        if (layoutChanged) SavePartitionSnapshot(force: true);

                        string partPath = Path.Combine(stateDir, part.File);
                        lock (workLock)
                        {
                            long fileLen = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
                            part.Downloaded = Math.Min(fileLen, part.Length);
                            activeParts.Add(part);
                        }
                        try
                        {
                            await DownloadPartAsync(workerPrimaryClient, mirrorClient, o, probe, stateDir, part,
                                workCts.Token, counter, limiter, pump, p, stats, slowWatchdog, cookieJar);
                        }
                        finally
                        {
                            lock (workLock) activeParts.Remove(part);
                        }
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
            });
            lock (listLock) workers.Add(task);
        }
        for (int i = 0; i < target; i++) Spawn();

        Task? growth = null;
        if (adaptive)
        {
            // 自适应连接：每秒量一次窗口吞吐；上一窗口刚加过路时要求吞吐提升 >=12% 才继续加，队列空了停止增长。
            growth = Task.Run(async () =>
            {
                long lastDone = counter.Value;
                var clock = Stopwatch.StartNew();
                double lastT = 0, prevSpeed = 0;
                bool grewLastTick = false;
                while (!workCts.IsCancellationRequested && Volatile.Read(ref started) < maxWorkers)
                {
                    try { await Task.Delay(1000, workCts.Token); } catch { break; }
                    long cur = counter.Value;
                    double now = clock.Elapsed.TotalSeconds;
                    double speed = (cur - lastDone) / Math.Max(0.05, now - lastT);
                    lastDone = cur;
                    lastT = now;
                    if (failure != null) break;
                    int remainingParts;
                    lock (workLock) remainingParts = work.Count;
                    if (remainingParts <= 0) break;
                    if (ShouldGrowAdaptiveConnections(speed, prevSpeed, grewLastTick,
                            Volatile.Read(ref started), maxWorkers, remainingParts))
                    {
                        Spawn();
                        grewLastTick = true;
                    }
                    else
                    {
                        grewLastTick = false;
                    }
                    prevSpeed = speed;
                }
            });
        }

        Task? wdTask = slowWatchdog != null
            ? Task.Run(() => slowWatchdog.RunAsync(wdCts.Token,
                () => total > 0 ? (double)counter.Value / total : 0))
            : null;

        try
        {
            while (true)
            {
                Task[] snapshot;
                lock (listLock) snapshot = workers.ToArray();
                await Task.WhenAll(snapshot);
                if (growth != null) await growth;
                lock (listLock)
                {
                    if (workers.Count == snapshot.Length) break;
                }
            }
        }
        finally
        {
            // 进入合并或报错退出前一定停掉看门狗并等它退出，杜绝后台任务越界操作已结束的请求。
            try { wdCts.Cancel(); } catch { }
            if (wdTask != null)
            {
                try { await wdTask; } catch { }
            }
        }

        ct.ThrowIfCancellationRequested();
        if (failure != null)
        {
            if (failure is RemoteChangedException rce)
                return Fail(rce.Message, sw.Elapsed.TotalSeconds, 2);
            if (failure is ServerBusyException busy) busy.ActiveWorkers = Math.Max(1, started);
            throw failure;
        }
        if (splits > 0)
            Note(o, "Dynamic split: +" + splits + " parallel ranges");
        if (steals > 0)
            Note(o, "Work steal: +" + steals + " ranges claimed by idle workers");
        if (slowWatchdog != null && slowWatchdog.PreemptTotal > 0)
            Note(o, "Slow watchdog: preempted " + slowWatchdog.PreemptTotal + " slow connection(s)");
        if (adaptive && started > o.ThreadsMin)
            Note(o, "Adaptive connections: " + o.ThreadsMin + " -> " + started);
        if (o.Mirrors.Count > 0)
            Note(o, stats.Describe());

        string tempOut = output + ".lensing-merge";
        string sha = "";
        string? mergeError = null;
        TryDeleteQuiet(tempOut);
        long mergeFreeBytes = TryGetMergeFreeBytes(Path.GetDirectoryName(output) ?? ".");
        if (IsMergeSpaceInsufficient(mergeFreeBytes, total))
        {
            return Fail("磁盘剩余空间不足，无法合并分段（还需约 " + Fmt.Bytes(total) +
                        "，当前可用约 " + Fmt.Bytes(Math.Max(0, mergeFreeBytes)) +
                        "）；已保留全部分片，腾出空间后重试即可续传合并", sw.Elapsed.TotalSeconds, 1);
        }
        try
        {
            using var sha256 = SHA256.Create();
            using (var outFs = new FileStream(tempOut, FileMode.Create, FileAccess.Write, FileShare.None,
                       1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
                long mergedBytes = 0;
                int lastMergePct = -1;
                try
                {
                    long expectedTotal = state.Parts.Sum(pt => pt.Length);
                    if (expectedTotal != total)
                        throw new IOException("分片区间总长与文件大小不一致（拒绝合并）");
                    foreach (var part in state.Parts.OrderBy(p => p.Start))
                    {
                        ct.ThrowIfCancellationRequested();
                        long leftInPart = part.Length;
                        using var fs = new FileStream(Path.Combine(stateDir, part.File), FileMode.Open,
                            FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
                        // 严格按该分片声明长度读取：绝不把文件里超出 End 的任何字节拼进成品；不足则报错不交付。
                        while (leftInPart > 0)
                        {
                            int n = await fs.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, leftInPart)), ct);
                            if (n <= 0) throw new IOException("分段文件字节数不足（拒绝合并）：" + part.File);
                            sha256.TransformBlock(buffer, 0, n, null, 0);
                            await outFs.WriteAsync(buffer.AsMemory(0, n), ct);
                            leftInPart -= n;
                            mergedBytes += n;
                            int pct = total > 0 ? (int)(mergedBytes * 100L / total) : 100;
                            if (pct != lastMergePct)
                            {
                                lastMergePct = pct;
                                progress?.Report(new DownloadProgress
                                {
                                    Done = mergedBytes, Total = total, Speed = 0,
                                    Fraction = total > 0 ? (double)mergedBytes / total : 1.0,
                                    Note = "正在合并 " + pct.ToString(CultureInfo.InvariantCulture) + "%",
                                    OutputPath = output
                                });
                            }
                        }
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
                await outFs.FlushAsync(ct);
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
            Done = size, Total = size, Speed = 0, Eta = TimeSpan.Zero, Fraction = 1, OutputPath = output
        });
        return new DownloadResult
        {
            Ok = true, ExitCode = 0, OutputPath = output, Size = size, Sha256 = sha,
            Seconds = sw.Elapsed.TotalSeconds
        };
    }

    private sealed class SourceStats
    {
        private readonly string[] _sources;
        private readonly long[] _chunks;
        private readonly long[] _reqs;
        public SourceStats(string primary, List<string> mirrors)
        {
            _sources = new string[1 + mirrors.Count];
            _sources[0] = primary;
            for (int i = 0; i < mirrors.Count; i++) _sources[i + 1] = mirrors[i];
            _chunks = new long[_sources.Length];
            _reqs = new long[_sources.Length];
        }
        public int Count => _sources.Length;
        public string Url(int i) => _sources[i];
        public void Request(int i) => Interlocked.Increment(ref _reqs[i]);
        public void ChunkDone(int i) => Interlocked.Increment(ref _chunks[i]);
        public string Describe()
        {
            var sb = new StringBuilder("Source stats:");
            for (int i = 0; i < _sources.Length; i++)
            {
                sb.Append(i == 0 ? " primary: " : " mirror: ").Append(_chunks[i])
                  .Append(" chunks / ").Append(_reqs[i]).Append(" reqs;");
            }
            return sb.ToString();
        }
    }

    private static async Task DownloadPartAsync(HttpClient client, HttpClient? mirrorClient,
        DownloadOptions o, ProbeInfo probe, string stateDir, PartState part, CancellationToken ct,
        Counter counter, RateLimiter limiter, ProgressPump pump, int partIndex, SourceStats stats,
        SlowConnWatchdog? slowWatchdog = null, CookieContainer? cookieJar = null)
    {
        string path = Path.Combine(stateDir, part.File);
        int failedAttempts = 0;
        int localPreempts = 0;
        int rotation = 0;
        int maxRetries = Math.Max(0, o.Retries) + Math.Max(0, o.Mirrors.Count);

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
            if (have >= part.Length)
            {
                lock (part.Sync) { part.Downloaded = have; part.Finished = true; }
                return;
            }
            long before = have;
            lock (part.Sync) { part.Downloaded = have; part.Finished = false; }

            int src = (partIndex + rotation) % stats.Count;
            string currentUrl = stats.Url(src);
            bool primarySource = src == 0;
            // 分片默认直连探测到的最终 URL（probe.FinalUrl，省掉每片重走 302）；
            // 若与 o.Url 不同且本轮重试过仍未下成，主源重试回退 o.Url 再试一次。
            if (primarySource && failedAttempts > 0 && !string.Equals(currentUrl, o.Url, StringComparison.OrdinalIgnoreCase))
                currentUrl = o.Url;
            stats.Request(src);

            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(currentUrl));
                // 只有主链接才带 Cookie / Authorization / URL 里的账号密码；镜像站一律匿名请求。
                ApplyHeaders(req, o, primarySource);
                req.Headers.Range = new RangeHeaderValue(part.Start + have, part.End);
                // 所有主源分片请求（包括 have==0 的新分片）都带 If-Range：远端换过文件时服务器回 200 全文而不是 206。
                // 弱 ETag（W/…）不能用于 If-Range（RFC 9110）；没有强 ETag 时用 Last-Modified 日期做校验。
                // 镜像站 ETag 通常与主站不同，镜像请求不带 If-Range。
                bool sentIfRange = false;
                if (primarySource)
                {
                    if (IsStrongETag(probe.ETag))
                    {
                        try { req.Headers.IfRange = new RangeConditionHeaderValue(probe.ETag); sentIfRange = true; }
                        catch { }
                    }
                    else if (probe.LastModified.Length > 0 &&
                             DateTimeOffset.TryParse(probe.LastModified, CultureInfo.InvariantCulture,
                                 DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var ifRangeDate))
                    {
                        try { req.Headers.IfRange = new RangeConditionHeaderValue(ifRangeDate); sentIfRange = true; }
                        catch { }
                    }
                }

                // 等响应头 / 读响应体都受同一个空闲超时看门狗保护：连接卡住不会无限等下去。
                using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(attemptCts.Token);
                HttpClient http = primarySource ? client : (mirrorClient ?? client);
                using var resp = await StallAsync(watchdog, attemptCts.Token,
                    t => SendWithRedirectsAsync(http, req, o, primarySource ? cookieJar : null, primarySource, t), "连接超时");
                if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                {
                    if (have >= part.Length) return;
                    // 416 说明请求的偏移超出当前远端文件大小，原地退避重试不会让它变有效。
                    throw new FatalHttpException("HTTP 416 请求的分段范围超出文件大小");
                }
                int status = (int)resp.StatusCode;
                if (status == 429 || status == 503)
                    throw new RetryAfterException("HTTP " + status + " " + resp.ReasonPhrase, ParseRetryAfter(resp));
                if (status >= 400 && status < 500 && status != 408)
                    throw new FatalHttpException("HTTP " + status + " " + resp.ReasonPhrase);
                resp.EnsureSuccessStatusCode();
                var served = resp.Content.Headers.ContentRange;

                // 主源响应若带强 ETag，必须与探测时的强 ETag 一致；否则说明远端文件在下载中途被换过。
                if (primarySource && IsStrongETag(probe.ETag))
                {
                    string respETag = resp.Headers.ETag?.ToString() ?? "";
                    if (IsStrongETag(respETag) && !string.Equals(respETag, probe.ETag, StringComparison.Ordinal))
                        throw new RemoteChangedException(
                            "remote file changed during download (ETag mismatch); partial data was not merged, use --force to restart");
                }

                // 有的站点（如 ModelScope）对 Range 请求回 200 + Content-Range + 精确的分段长度；范围完全吻合时按分段处理。
                bool disguisedPartial = resp.StatusCode == HttpStatusCode.OK && served != null &&
                    served.From is long rf && served.To is long rt && served.Length is long rl &&
                    rl == probe.Size && rf == part.Start + have && rt == part.End &&
                    resp.Content.Headers.ContentLength == part.Length - have;
                if (resp.StatusCode == HttpStatusCode.OK && part.Length < probe.Size && !disguisedPartial)
                {
                    // 主源带了 If-Range 却收到整文件 200：按 HTTP 语义代表校验器不匹配（远端已换文件），立即整轮中止。
                    if (primarySource && sentIfRange)
                        throw new RemoteChangedException(
                            "remote file changed during download (If-Range returned 200 instead of 206); partial data was not merged, use --force to restart");
                    throw new IOException("服务器忽略了分段 Range 请求");
                }

                if (resp.StatusCode == HttpStatusCode.OK && have > 0 && !disguisedPartial)
                {
                    // 整个文件只有一段，而服务器从头发送：从头写，不能接在旧数据后面。
                    counter.Add(-have);
                    have = 0;
                    before = 0;
                    lock (part.Sync) part.Downloaded = 0;
                }
                if (resp.StatusCode == HttpStatusCode.PartialContent && served != null &&
                    ((served.From is long from && from != part.Start + have) ||
                     (served.Length is long full && full != probe.Size)))
                    throw new IOException("服务器返回的分段范围或文件大小不符");

                long written = have;
                using var fs = new FileStream(path, have > 0 ? FileMode.Append : FileMode.Create,
                    FileAccess.Write, FileShare.Read, 64 * 1024, FileOptions.Asynchronous);
                using var stream = await StallAsync(watchdog, attemptCts.Token,
                    t => resp.Content.ReadAsStreamAsync(t), "连接超时");
                long wdId = slowWatchdog != null ? slowWatchdog.Register(part, attemptCts) : 0;
                var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
                try
                {
                    while (true)
                    {
                        // 每次循环在 Sync 锁内按当前 part.Length 计算剩余；与窃取方共享同一把锁保证无时间差窗口。
                        long remainingNow;
                        lock (part.Sync) remainingNow = part.Length - written;
                        if (remainingNow <= 0) break;
                        int want = (int)Math.Min(limiter.ReadSize(buffer.Length), remainingNow);
                        int n = await StallAsync(watchdog, attemptCts.Token,
                            t => stream.ReadAsync(buffer.AsMemory(0, want), t), "读取超时");
                        if (n <= 0) break;
                        await limiter.WaitAsync(n, attemptCts.Token);
                        int writeN;
                        lock (part.Sync)
                        {
                            // 原子预留：先按当前收缩后的 part.Length 算出确切可写 writeN 并推进游标，再锁外写盘。
                            // 后续窃取在 Sync 内只会按 >= 已预留游标收缩，绝不会把已预留字节切出界。
                            long allowed = part.Length - written;
                            writeN = allowed <= 0 ? 0 : (int)Math.Min((long)n, allowed);
                            if (writeN > 0)
                            {
                                written += writeN;
                                part.Downloaded = written;
                            }
                        }
                        if (writeN == 0) break;
                        try { await fs.WriteAsync(buffer.AsMemory(0, writeN), ct); }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception wex)
                        {
                            throw new DiskWriteException("写入分片文件失败（请检查磁盘空间与权限）：" + wex.Message, wex);
                        }
                        counter.Add(writeN);
                    }
                }
                finally
                {
                    if (slowWatchdog != null && wdId != 0) slowWatchdog.End(wdId);
                    ArrayPool<byte>.Shared.Return(buffer);
                }
                bool partDoneNow;
                lock (part.Sync)
                {
                    partDoneNow = part.Length - written <= 0;
                    if (partDoneNow) part.Finished = true;
                }
                try { await fs.FlushAsync(ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception wex)
                {
                    throw new DiskWriteException("写入分片文件失败（请检查磁盘空间与权限）：" + wex.Message, wex);
                }
                if (partDoneNow)
                {
                    stats.ChunkDone(src);
                    return;
                }
                // 交给下面的重试逻辑，保证有退避、有次数上限。
                throw new IOException("连接提前结束");
            }
            catch (OperationCanceledException) when (attemptCts.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                // 慢连接看门狗主动掐断本连接重连：已落盘字节原样保留，不消耗失败重试预算。
                // 文件已在 using 作用域退出时关闭并冲刷，下一轮从 part.Start + have 精确断点重连。
                localPreempts++;
                rotation++;
                if (localPreempts > 64)
                {
                    // 极端兜底：即便看门狗计数异常也不能无限重连。
                    failedAttempts++;
                    if (failedAttempts > maxRetries)
                        throw new IOException("分段下载失败（慢速连接被多次重置后仍无进展）");
                }
                await Task.Delay(80, ct);
                continue;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (RemoteChangedException)
            {
                throw;
            }
            catch (DiskWriteException ex)
            {
                throw new IOException("分段下载失败（" + ex.Message + "）", ex);
            }
            catch (FatalHttpException ex)
            {
                // 404 / 416 之类的错误重试也没用：立刻失败并说明原因。
                throw new IOException("分段下载失败（" + ex.Message + "）", ex);
            }
            catch (Exception ex)
            {
                // 保留已经写进分片的半截数据：下一次从断点继续，而不是从分片起点清空重来。
                // 只有实质进展（本次新写入 >= 64 KiB，或 >= 本次剩余区间的 1/4，或已下完该分片）才重置重试额度；
                // 每次只发几字节就断开的滴流连接会正常消耗重试次数直至失败，不会无限挂住。
                long now = File.Exists(path) ? new FileInfo(path).Length : 0;
                long gained = now - before;
                long remainingBefore = Math.Max(1, part.Length - before);
                bool meaningfulProgress = gained > 0 &&
                    (gained >= 64 * 1024 || gained * 4 >= remainingBefore || now >= part.Length);
                if (meaningfulProgress) failedAttempts = 0;
                else failedAttempts++;
                rotation++;

                if (failedAttempts > maxRetries)
                {
                    string detail = DescribeRequestError(ex);
                    if (ex is not DiskWriteException && IsConcurrencyRejected(ex))
                        throw new ServerBusyException("分段下载失败（" + detail + "）", ex, (ex.Message ?? "").Trim());
                    throw new IOException("分段下载失败（" + detail + "）", ex);
                }
                TimeSpan? retryAfter = (ex as RetryAfterException)?.RetryAfter;
                int delayMs;
                if (retryAfter.HasValue) delayMs = (int)Math.Clamp(retryAfter.Value.TotalMilliseconds, 50, 120_000);
                else if (meaningfulProgress) delayMs = 100;
                else delayMs = Math.Min(8000, 400 * Math.Max(1, failedAttempts));
                await Task.Delay(delayMs, ct);
            }
        }
    }

    private async Task<DownloadResult> DownloadWholeAsync(DownloadOptions o, HttpClient client,
        ProbeInfo probe, string output, IProgress<DownloadProgress>? progress,
        CancellationToken ct, Stopwatch sw, CookieContainer? cookieJar = null)
    {
        string stateDir = output + ".lensing";
        string part = Path.Combine(stateDir, "whole.bin");
        Counter counter = new Counter(0);
        long total = probe.Size;
        var limiter = new RateLimiter(o.LimitBytesPerSec);
        using var pump = new ProgressPump(progress, () => counter.Value, () => total, null);

        // 不支持 Range 的服务器在协议上无法按字节断点续传；但单次任务内必须按 --retries 做有界断流/超时/5xx/429 重试。
        int failedAttempts = 0;
        int maxRetries = Math.Max(0, o.Retries);

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (Directory.Exists(stateDir)) Directory.Delete(stateDir, true);
            Directory.CreateDirectory(stateDir);
            counter = new Counter(0);
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(o.Url));
                ApplyHeaders(req, o);
                using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(attemptCts.Token);
                using var resp = await StallAsync(watchdog, attemptCts.Token,
                    t => SendWithRedirectsAsync(client, req, o, cookieJar, true, t), "连接超时");
                int status = (int)resp.StatusCode;
                if (status == 429 || status == 503)
                    throw new RetryAfterException("HTTP " + status + " " + resp.ReasonPhrase, ParseRetryAfter(resp));
                if (status >= 400 && status < 500 && status != 408)
                    throw new FatalHttpException("HTTP " + status + " " + resp.ReasonPhrase);
                resp.EnsureSuccessStatusCode();

                total = resp.Content.Headers.ContentLength ?? probe.Size;
                progress?.Report(new DownloadProgress { Done = 0, Total = total, OutputPath = output });
                string sha;
                using (var fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.Read,
                           128 * 1024, FileOptions.Asynchronous))
                using (var stream = await StallAsync(watchdog, attemptCts.Token,
                           t => resp.Content.ReadAsStreamAsync(t), "连接超时"))
                using (var sha256 = SHA256.Create())
                {
                    var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
                    try
                    {
                        while (true)
                        {
                            int n = await StallAsync(watchdog, attemptCts.Token, t => stream.ReadAsync(
                                buffer.AsMemory(0, limiter.ReadSize(buffer.Length)), t), "读取超时");
                            if (n <= 0) break;
                            await limiter.WaitAsync(n, attemptCts.Token);
                            try { await fs.WriteAsync(buffer.AsMemory(0, n), ct); }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception wex)
                            {
                                throw new DiskWriteException("写入文件失败（请检查磁盘空间与权限）：" + wex.Message, wex);
                            }
                            // 边下边算哈希，省掉下完后把整文件再读一遍的 HashFile。
                            sha256.TransformBlock(buffer, 0, n, null, 0);
                            counter.Add(n);
                        }
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(buffer);
                    }
                    try { await fs.FlushAsync(ct); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception wex)
                    {
                        throw new DiskWriteException("写入文件失败（请检查磁盘空间与权限）：" + wex.Message, wex);
                    }
                    sha256.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                    sha = sha256.Hash != null ? Convert.ToHexString(sha256.Hash).ToLowerInvariant() : "";
                }

                long writtenLen = new FileInfo(part).Length;
                if (total > 0 && writtenLen != total)
                    throw new IOException("连接提前结束（收到 " + writtenLen + "/" + total + " 字节）");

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
            catch (DiskWriteException ex)
            {
                throw new IOException(ex.Message, ex);
            }
            catch (FatalHttpException ex)
            {
                throw new IOException(ex.Message, ex);
            }
            catch (Exception ex)
            {
                // 非 Range 重试每次从 0 重下 whole.bin，半截文件字节不算有效进展，每次都消耗一次重试额度。
                failedAttempts++;
                if (failedAttempts > maxRetries)
                    throw new IOException(DescribeRequestError(ex), ex);
                TimeSpan? retryAfter = (ex as RetryAfterException)?.RetryAfter;
                int delayMs;
                if (retryAfter.HasValue) delayMs = (int)Math.Clamp(retryAfter.Value.TotalMilliseconds, 50, 120_000);
                else delayMs = Math.Min(8000, 400 * Math.Max(1, failedAttempts));
                await Task.Delay(delayMs, ct);
            }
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

    private static int ReadEnvInt(string name, int def, int min, int max)
    {
        string? raw = Environment.GetEnvironmentVariable(name);
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v))
            return Math.Clamp(v, min, max);
        return def;
    }

    private static double ReadEnvDouble(string name, double def, double min, double max)
    {
        string? raw = Environment.GetEnvironmentVariable(name);
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
            return Math.Clamp(v, min, max);
        return def;
    }

    /// <summary>
    /// 慢连接预抢占纯判定规则（自研实现）：
    /// - 连接太新（age &lt; minAge）、分片剩余太少（remaining &lt; minRemain）、超出每片预抢占次数上限时不动；
    /// - 有健康同伴参照时：要求同伴中位速度健康（≥2 倍下限且 ≥2.5 倍候选速度）且候选明显慢于同伴
    ///   （低于绝对下限或 &lt; 同伴中位的 35%）——同伴也慢说明是整体/服务器限速，绝不盲目重连；
    /// - 没有同伴（只剩最后一条尾巴连接）：只在该连接低于绝对速度下限（默认 32 KiB/s）时重连碰运气，
    ///   严格受每片次数与冷却约束（最坏只是多做几次断点重连，不丢已下字节、不伤正常下载）。
    /// </summary>
    internal static bool ShouldPreemptSlowConnection(double candSpeedBps, double medianPeerBps,
        double ageSec, double minAgeSec, long remainingBytes, long minRemainBytes,
        double minSpeedBps, int preemptsSoFar, int maxPreempts)
    {
        if (maxPreempts <= 0 || preemptsSoFar >= maxPreempts) return false;
        if (minSpeedBps <= 0 || double.IsNaN(candSpeedBps)) return false;
        if (ageSec < minAgeSec) return false;
        if (remainingBytes < minRemainBytes) return false;

        bool slowAbsolute = candSpeedBps < minSpeedBps;
        if (medianPeerBps > 0)
        {
            bool slowRelative = candSpeedBps < medianPeerBps * 0.35;
            if (!slowAbsolute && !slowRelative) return false;
            return medianPeerBps >= minSpeedBps * 2 && medianPeerBps >= candSpeedBps * 2.5;
        }
        return slowAbsolute;
    }

    /// <summary>
    /// 慢连接看门狗：周期性对各活跃连接的滑窗速度做对照，把明显掉队且剩余还很多的连接断点重连。
    /// 只取消该连接自己的 attemptCts（不动全局 workCts，也不丢任何已写盘字节）。
    /// </summary>
    private sealed class SlowConnWatchdog
    {
        private sealed class AttemptInfo
        {
            public PartState Part = null!;
            public CancellationTokenSource Cts = null!;
            public long StartMs;
            public long LastTickMs;
            public long PrevPartDownloaded;
            public double WindowBps;
        }

        private readonly object _gate = new();
        private readonly Dictionary<long, AttemptInfo> _active = new();
        private readonly Dictionary<PartState, (int Count, long LastMs)> _penalties = new();
        private long _nextId;
        private long _preemptTotal;

        private readonly TimeSpan _interval;
        private readonly double _minAgeSec, _endgameAgeSec, _cooldownSec, _minSpeedBps;
        private readonly long _minRemainBytes;
        private readonly int _maxPerPart, _maxPerTick;

        public long PreemptTotal => Interlocked.Read(ref _preemptTotal);

        public SlowConnWatchdog()
        {
            _interval = TimeSpan.FromSeconds(ReadEnvDouble("LENSING_WD_INTERVAL_SEC", 2.0, 0.2, 60));
            _minAgeSec = ReadEnvDouble("LENSING_WD_MIN_AGE_SEC", 15, 0.5, 3600);
            _endgameAgeSec = ReadEnvDouble("LENSING_WD_ENDGAME_AGE_SEC", 6, 0.5, 3600);
            _cooldownSec = ReadEnvDouble("LENSING_WD_COOLDOWN_SEC", 10, 0.5, 600);
            _minSpeedBps = ReadEnvDouble("LENSING_WD_MIN_KIB_S", 32, 1, 100_000) * 1024;
            _minRemainBytes = (long)(ReadEnvDouble("LENSING_WD_MIN_REMAIN_KIB", 1024, 16, 100_000_000) * 1024);
            _maxPerPart = (int)ReadEnvDouble("LENSING_WD_MAX_PREEMPT", 3, 1, 20);
            _maxPerTick = (int)ReadEnvDouble("LENSING_WD_MAX_PER_TICK", 2, 1, 16);
        }

        public long Register(PartState part, CancellationTokenSource attemptCts)
        {
            long id = Interlocked.Increment(ref _nextId);
            long now = Environment.TickCount64;
            var info = new AttemptInfo
            {
                Part = part, Cts = attemptCts, StartMs = now, LastTickMs = now,
                PrevPartDownloaded = part.Downloaded, WindowBps = 0
            };
            lock (_gate) _active[id] = info;
            return id;
        }

        public void End(long id)
        {
            if (id == 0) return;
            lock (_gate) _active.Remove(id);
        }

        public async Task RunAsync(CancellationToken ct, Func<double> progressFraction)
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(_interval, ct);
                    List<AttemptInfo> cancelList;
                    lock (_gate)
                    {
                        cancelList = EvaluateLocked(progressFraction());
                    }
                    foreach (var a in cancelList)
                    {
                        try { a.Cts.Cancel(); } catch { }
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // normal shutdown
            }
            catch
            {
                // 看门狗自身异常绝不影响下载主流程。
            }
        }

        private List<AttemptInfo> EvaluateLocked(double fraction)
        {
            long now = Environment.TickCount64;
            var all = _active.Values.ToList();
            foreach (var a in all)
            {
                double dt = (now - a.LastTickMs) / 1000.0;
                if (dt >= 0.15)
                {
                    long cur = a.Part.Downloaded;
                    a.WindowBps = Math.Max(0, (cur - a.PrevPartDownloaded) / dt);
                    a.PrevPartDownloaded = cur;
                    a.LastTickMs = now;
                }
            }

            double minAge = fraction >= 0.85 ? Math.Min(_minAgeSec, _endgameAgeSec) : _minAgeSec;
            var picks = new List<(AttemptInfo A, double Rank)>();
            foreach (var a in all)
            {
                double ageSec = (now - a.StartMs) / 1000.0;
                long rem = a.Part.Length - a.Part.Downloaded;

                // 取足够老、正在跑的对照连接的速度中位数，避免刚建立还没起速的新连接拉低参照值。
                var peerSpeeds = new List<double>();
                foreach (var other in all)
                {
                    if (ReferenceEquals(other, a)) continue;
                    double oAge = (now - other.StartMs) / 1000.0;
                    if (oAge >= Math.Min(_minAgeSec, 5.0)) peerSpeeds.Add(other.WindowBps);
                }
                double medianPeer = Median(peerSpeeds);

                _penalties.TryGetValue(a.Part, out var pen);
                if (pen.Count > 0 && now - pen.LastMs < _cooldownSec * 1000) continue;

                if (!ShouldPreemptSlowConnection(a.WindowBps, medianPeer, ageSec, minAge, rem,
                        _minRemainBytes, _minSpeedBps, pen.Count, _maxPerPart))
                    continue;

                double ratio = a.WindowBps / Math.Max(1.0, Math.Max(_minSpeedBps, medianPeer));
                picks.Add((a, ratio));
            }

            var chosen = picks.OrderBy(p => p.Rank).Take(_maxPerTick).Select(p => p.A).ToList();
            foreach (var a in chosen)
            {
                _penalties.TryGetValue(a.Part, out var pen);
                _penalties[a.Part] = (pen.Count + 1, now);
            }
            _preemptTotal += chosen.Count;
            return chosen;
        }

        private static double Median(List<double> values)
        {
            if (values.Count == 0) return 0;
            values.Sort();
            int n = values.Count;
            return n % 2 == 1 ? values[n / 2] : (values[n / 2 - 1] + values[n / 2]) / 2.0;
        }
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
        private readonly string _outputPath;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;
        private int _disposed;

        public ProgressPump(IProgress<DownloadProgress>? sink, Func<long> done, Func<long> total,
            Func<double?>? fraction, string outputPath = "")
        {
            _sink = sink;
            _done = done;
            _total = total;
            _fraction = fraction;
            _outputPath = outputPath ?? "";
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
                        Eta = TimeSpan.FromSeconds(eta), Fraction = _fraction?.Invoke(),
                        OutputPath = _outputPath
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
