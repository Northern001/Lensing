using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Lensing.App;

public sealed class ApiServer : IDisposable
{
    private readonly DownloadManager _manager;
    private readonly DownloadEngine _engine = new();

    /// <summary>字节缓冲里找 HTTP 头结束的 CRLFCRLF，返回其起始下标（按字节，避免非 ASCII 头被截断）。</summary>
    private static int FindHeaderEnd(byte[] data, int length)
    {
        for (int i = 0; i + 3 < length; i++)
        {
            if (data[i] == 0x0D && data[i + 1] == 0x0A &&
                data[i + 2] == 0x0D && data[i + 3] == 0x0A)
                return i;
        }
        return -1;
    }

    private static bool FixedEquals(string a, string b)
    {
        byte[] x = Encoding.UTF8.GetBytes(a);
        byte[] y = Encoding.UTF8.GetBytes(b);
        return x.Length == y.Length && CryptographicOperations.FixedTimeEquals(x, y);
    }
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Thread? _thread;

    public int Port { get; private set; }
    public string Token { get; private set; } = "";
    public bool Running { get; private set; }
    public string LastError { get; private set; } = "";

    public event Action? StatusChanged;

    public ApiServer(DownloadManager manager) => _manager = manager;

    public bool Start(int port, string token)
    {
        Stop();
        Port = port;
        Token = token ?? "";
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            listener.Start(32);
            _listener = listener;
            _cts = new CancellationTokenSource();
            Running = true;
            LastError = "";
            _thread = new Thread(() => AcceptLoop(_cts.Token))
            {
                IsBackground = true,
                Name = "Lensing API"
            };
            _thread.Start();
            StatusChanged?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("api", "start failed on port " + port + ": " + ex.Message, ex);
            Running = false;
            LastError = ex.Message;
            _listener = null;
            StatusChanged?.Invoke();
            return false;
        }
    }

    public void Stop()
    {
        Running = false;
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
        try { _cts?.Dispose(); } catch { }
        _cts = null;
        if (_thread != null && _thread.IsAlive)
        {
            try { _thread.Join(500); } catch { }
        }
        _thread = null;
        StatusChanged?.Invoke();
    }

    public void Dispose() => Stop();

    private void AcceptLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = _listener!.AcceptTcpClient();
            }
            catch (SocketException)
            {
                if (ct.IsCancellationRequested) break;
                continue;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (InvalidOperationException)
            {
                break;
            }
            _ = Task.Run(() => HandleClientAsync(client), CancellationToken.None);
        }
    }

    // 每个请求自己的 CORS 回显值（扩展/本机来源回显 Origin + Vary: Origin；无 Origin 的本地脚本保持 *）
    private static readonly AsyncLocal<string> CorsOrigin = new();

    private static readonly HashSet<string> AllowedOrigins = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome-extension://nccabneokjklhpbchcnmfofhhngipjhp",
        "chrome-extension://gjkcpjgebdbihimlaegegcbpekcihkic",
        "chrome-extension://lagknohbkbcgegjngbnlaffckppciab"
    };

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            client.NoDelay = true;
            try
            {
                using var stream = client.GetStream();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var ms = new MemoryStream();
                var buffer = new byte[8192];
                int headerEnd = -1;
                while (ms.Length < 64 * 1024)
                {
                    int n = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), timeout.Token);
                    if (n <= 0) break;
                    ms.Write(buffer, 0, n);
                    headerEnd = FindHeaderEnd(ms.GetBuffer(), (int)ms.Length);
                    if (headerEnd >= 0) break;
                }
                if (headerEnd < 0)
                {
                    await WriteAsync(stream, 400, "{\"ok\":false,\"error\":\"bad request\"}");
                    return;
                }

                string head = Encoding.UTF8.GetString(ms.GetBuffer(), 0, headerEnd);
                var lines = head.Split("\r\n");
                string requestLine = lines[0];
                var parts = requestLine.Split(' ');
                if (parts.Length < 3)
                {
                    await WriteAsync(stream, 400, "{\"ok\":false,\"error\":\"bad request line\"}");
                    return;
                }

                string method = parts[0].ToUpperInvariant();
                string target = parts[1];
                string path = target;
                string query = "";
                int qmark = target.IndexOf('?');
                if (qmark >= 0)
                {
                    path = target.Substring(0, qmark);
                    query = target.Substring(qmark + 1);
                }

                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                bool duplicateHost = false;
                for (int i = 1; i < lines.Length; i++)
                {
                    int colon = lines[i].IndexOf(':');
                    if (colon <= 0) continue;
                    string hname = lines[i].Substring(0, colon).Trim();
                    if (hname.Equals("Host", StringComparison.OrdinalIgnoreCase) &&
                        headers.ContainsKey(hname))
                        duplicateHost = true;
                    headers[hname] = lines[i].Substring(colon + 1).Trim();
                }
                if (duplicateHost)
                {
                    await WriteAsync(stream, 403, "{\"ok\":false,\"error\":\"duplicate host\"}");
                    return;
                }

                if (!IsLocalHost(headers.TryGetValue("Host", out var host) ? host : ""))
                {
                    await WriteAsync(stream, 403, "{\"ok\":false,\"error\":\"forbidden host\"}");
                    return;
                }
                if (!AllowedCaller(headers))
                {
                    await WriteAsync(stream, 403, "{\"ok\":false,\"error\":\"origin not allowed\"}");
                    return;
                }
                CorsOrigin.Value = headers.TryGetValue("Origin", out var reqOrigin) && reqOrigin.Length > 0
                    ? reqOrigin.Trim().TrimEnd('/')
                    : "*";
                if (headers.TryGetValue("Content-Length", out var clValue) &&
                    (!long.TryParse(clValue.Trim(), out long clLen) || clLen != 0))
                {
                    await WriteAsync(stream, 413, "{\"ok\":false,\"error\":\"request body not allowed\"}");
                    return;
                }

                if (method == "OPTIONS")
                {
                    await WriteAsync(stream, 204, "");
                    return;
                }
                if (method != "GET")
                {
                    await WriteAsync(stream, 405, "{\"ok\":false,\"error\":\"only GET is supported\"}");
                    return;
                }

                var queryMap = ParseQuery(query);
                if (!string.IsNullOrEmpty(Token) && !FixedEquals(GetParam(queryMap, "token"), Token))
                {
                    await WriteAsync(stream, 401, "{\"ok\":false,\"error\":\"invalid token\"}");
                    return;
                }

                var (status, body) = await HandleRequestAsync(path, queryMap, timeout.Token);
                await WriteAsync(stream, status, body);
            }
            catch (Exception)
            {
                // Client disconnects and timeouts are normal; nothing to do.
            }
        }
    }

    private static bool IsLocalHost(string host)
    {
        if (string.IsNullOrEmpty(host)) return true;
        string h = host.Trim();
        if (h.StartsWith("[", StringComparison.Ordinal))
        {
            int end = h.IndexOf(']');
            h = end > 0 ? h.Substring(1, end - 1) : h;
        }
        else
        {
            int colon = h.LastIndexOf(':');
            if (colon > 0 && h.IndexOf(':') == colon) h = h.Substring(0, colon);
        }
        return h.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
               h.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
               h.Equals("::1", StringComparison.OrdinalIgnoreCase);
    }

    // Plain GETs from a web page (<img>, navigation) carry no Origin, yet they
    // could still add downloads or overwrite a saved netdisk login. Browsers
    // label those with Referer and/or Sec-Fetch-*; curl and scripts send none.
    private static bool AllowedCaller(Dictionary<string, string> headers)
    {
        if (headers.TryGetValue("Origin", out var origin)) return AllowedOrigin(origin);
        if (headers.TryGetValue("Referer", out var referer) && referer.Length > 0)
        {
            if (!Uri.TryCreate(referer, UriKind.Absolute, out var page) ||
                !AllowedOrigin(page.Scheme + "://" + page.Authority))
                return false;
        }
        return !(headers.TryGetValue("Sec-Fetch-Site", out var site) &&
                 site.Equals("cross-site", StringComparison.OrdinalIgnoreCase) &&
                 headers.TryGetValue("Sec-Fetch-Mode", out var mode) &&
                 !mode.Equals("cors", StringComparison.OrdinalIgnoreCase));
    }

    private static bool AllowedOrigin(string origin)
    {
        string o = origin.Trim().TrimEnd('/');
        if (AllowedOrigins.Contains(o)) return true;
        // Compare the parsed host: a prefix check would also accept
        // http://localhost.evil.com.
        return Uri.TryCreate(o, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttp &&
               IsLocalHost(u.Host);
    }

    private async Task<(int Status, string Body)> HandleRequestAsync(string path,
        Dictionary<string, List<string>> q, CancellationToken ct)
    {
        var cfg = CoreEnv.Config;

        if (path == "/api/ping")
        {
            return (200, JsonSerializer.Serialize(new
            {
                ok = true,
                name = "Lensing",
                version = CoreEnv.Version,
                tasks = _manager.Snapshot().Count
            }));
        }

        if (path == "/api/probe")
        {
            string url = GetParam(q, "url");
            if (!DownloadEngine.IsHttp(url))
                return (400, Error("missing or invalid url"));
            if (url.Length > 8192 || url.Contains('\0'))
                return (400, Error("invalid url"));
            var headers = Multi(q, "header");
            string cookie = SanitizeHeaderValue(GetParam(q, "cookie"));
            string referer = SanitizeHeaderValue(GetParam(q, "referer"));
            var probe = await _engine.ProbeAsync(url, cfg.Proxy,
                headers.Select(x => SanitizeHeaderLine(x)).Where(x => x.Length > 0),
                cookie, referer, ct);
            if (!probe.Ok)
                return (200, JsonSerializer.Serialize(new
                {
                    ok = false, status = probe.Status, error = probe.Error
                }));
            return (200, JsonSerializer.Serialize(new
            {
                ok = true, status = probe.Status, size = probe.Size, range = probe.Range
            }));
        }

        if (path == "/api/resolve")
        {
            // The resolver command is only ever taken from Lensing.ini (or
            // auto-discovery next to the executable); requesters cannot supply
            // a program, so the API cannot be turned into a command launcher.
            string url = GetParam(q, "url");
            if (!DownloadEngine.IsHttp(url))
                return (400, Error("missing or invalid url"));
            if (url.Length > 8192 || url.Contains('\0'))
                return (400, Error("invalid url"));
            string cookie = SanitizeHeaderValue(GetParam(q, "cookie"));
            if (cookie.Length == 0)
            {
                var pan = PanServices.Of(url);
                if (pan != null &&
                    CoreEnv.Config.NetdiskCookies.TryGetValue(pan.Key, out var stored))
                    cookie = SanitizeHeaderValue(stored);
            }
            string password = SanitizeHeaderValue(GetParam(q, "password"));
            string command = Resolver.Command();
            if (command.Length == 0)
                return (200, Error("resolver not configured: set 'resolver' in Lensing.ini"));
            using var resolveCts = new CancellationTokenSource(TimeSpan.FromSeconds(125));
            var resolved = await Resolver.RunAsync(url, cookie, password, command, resolveCts.Token);
            if (!resolved.Handled)
            {
                if (resolved.Error.Length > 0) return (200, Error(resolved.Error));
                return (200, "{\"ok\":false,\"unhandled\":true}");
            }
            // 解析器认出了协议但输出有错（文件过多、缺 URL、没文件等）：Error 已写进结果，不能返回 ok:true。
            if (resolved.Error.Length > 0 && resolved.Files.Count == 0)
                return (200, Error(resolved.Error));

            return (200, FilesJson(resolved));
        }

        if (path == "/api/extract")
        {
            string url = GetParam(q, "url");
            if (!DownloadEngine.IsHttp(url))
                return (400, Error("missing or invalid url"));
            if (url.Length > 8192 || url.Contains('\0'))
                return (400, Error("invalid url"));
            string cookie = SanitizeHeaderValue(GetParam(q, "cookie"));
            string password = SanitizeHeaderValue(GetParam(q, "password"));
            if (!Extractor.IsAvailable)
                return (200, Error("extractor not configured: click Install yt-dlp in Settings (or set 'extractor' in the config)"));
            using var extractCts = new CancellationTokenSource(TimeSpan.FromSeconds(125));
            var extracted = await Extractor.RunAsync(url, cookie, password, extractCts.Token, true);
            if (!extracted.Handled)
            {
                if (extracted.Error.Length > 0) return (200, Error(extracted.Error));
                return (200, "{\"ok\":false,\"unhandled\":true}");
            }
            if (extracted.Error.Length > 0 && extracted.Files.Count == 0)
                return (200, Error(extracted.Error));
            if (Truthy(GetParam(q, "add")))
            {
                var ids = new List<int>();
                foreach (var f in extracted.Files)
                {
                    var task = _manager.Add(new TaskRequest
                    {
                        Url = f.Url,
                        Dir = cfg.Dir,
                        Name = DownloadEngine.CleanFileName(f.FileName),
                        Referer = f.Referer,
                        Cookie = string.IsNullOrWhiteSpace(f.Cookie) ? cookie : f.Cookie,
                        UserAgent = f.UserAgent,
                        AudioUrl = f.AudioUrl,
                        Threads = cfg.Threads,
                        IsApi = true,
                        ViaExtractor = true,
                        Start = true,
                        ResolveUrl = url,
                        ResolveCookie = cookie,
                        Password = password
                    });
                    if (task != null) ids.Add(task.Id);
                }
                return (200, JsonSerializer.Serialize(new { ok = true, ids }));
            }
            return (200, FilesJson(extracted));
        }


        if (path == "/api/netdisk-login")
        {
            // The browser extension syncs the user's own login state (cookies
            // or an Aliyun access token) to the per-service vault. Localhost,
            // extension-origin and token checks already ran above.
            string service = GetParam(q, "service").Trim().ToLowerInvariant();
            string value = PanServices.SanitizeCookie(GetParam(q, "value"));
            if (value.Length == 0) return (400, Error("missing value"));
            if (!PanServices.All.Any(s => s.Key == service))
                return (400, Error("unknown service"));
            try
            {
                // 与设置窗口的 ApplySettings 共用同一把锁：复制/替换/存盘必须是原子的，
                // 否则刚同步进来的登录态可能被另一线程换掉的旧配置字典覆盖。
                lock (Settings.SaveLock)
                {
                    var current = CoreEnv.Config;
                    current.SetNetdiskCookie(service, value);
                    current.Save();
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("netdisk", "login save: " + ex.Message, ex);
                return (200, Error("save failed: " + ex.Message));
            }
            return (200, JsonSerializer.Serialize(new { ok = true, service }));
        }

        if (path == "/api/download")
        {
            string url = GetParam(q, "url");
            if (!DownloadEngine.IsHttp(url) && !DownloadEngine.IsFtp(url))
                return (400, Error("missing or invalid url"));
            if (url.Length > 8192)
                return (414, Error("url too long"));
            if (url.Contains('\0'))
                return (400, Error("url contains NUL"));

            int threads = cfg.Threads;
            if (int.TryParse(GetParam(q, "threads"), out var th))
                threads = Math.Clamp(th, DownloadLimits.MinThreads, DownloadLimits.MaxThreads);
            int chunk = 0;
            if (int.TryParse(GetParam(q, "chunk"), out var ck))
                chunk = Math.Clamp(ck, 0, 65536);
            DateTime? startAt = null;
            string startRaw = GetParam(q, "start_at").Trim();
            if (startRaw.Length > 0)
            {
                if (long.TryParse(startRaw, out long unixTs) && unixTs > 0)
                    startAt = DateTimeOffset.FromUnixTimeSeconds(unixTs).LocalDateTime;
                else if (DateTime.TryParse(startRaw, System.Globalization.CultureInfo.InvariantCulture,
                             System.Globalization.DateTimeStyles.AssumeLocal, out var parsedStart))
                    startAt = parsedStart;
                else
                    return (400, Error("invalid start_at"));
            }
            double repeatMinutes = 0;
            string repeatRaw = GetParam(q, "repeat").Trim();
            if (repeatRaw.Length > 0)
            {
                if (!double.TryParse(repeatRaw, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out repeatMinutes) || repeatMinutes < 0)
                    return (400, Error("invalid repeat"));
                repeatMinutes = Math.Min(repeatMinutes, 60 * 24 * 365);
            }

            string audio = GetParam(q, "audio");
            if (audio.Length > 0 && (!DownloadEngine.IsHttp(audio) || audio.Length > 8192))
                audio = "";

            var mirrors = new List<string>();
            foreach (var raw in Multi(q, "mirror"))
            {
                if (raw.Length <= 8192 && DownloadEngine.IsHttp(raw) && !mirrors.Contains(raw))
                    mirrors.Add(raw);
            }

            var posts = new List<string>();
            foreach (var raw in Multi(q, "post"))
            {
                if (PostProcess.TryParse(raw, out var step, out _)) posts.Add(PostProcess.Format(step));
            }

            var headers = Multi(q, "header")
                .Select(SanitizeHeaderLine)
                .Where(x => x.Length > 0)
                .ToList();
            string cookie = SanitizeHeaderValue(GetParam(q, "cookie"));
            string referer = SanitizeHeaderValue(GetParam(q, "referer"));
            string output = GetParam(q, "output");
            if (output.Length > 255) output = output.Substring(0, 255);
            string name = DownloadEngine.CleanFileName(output);
            if (name.Length == 0) name = DownloadEngine.CleanFileName(GetParam(q, "name"));

            bool force = Truthy(GetParam(q, "force"));
            var request = new TaskRequest
            {
                Url = url,
                Dir = cfg.Dir,
                Name = name,
                ExplicitName = name.Length > 0,
                Threads = threads,
                ChunkKiB = chunk,
                Force = force,
                IsApi = true,
                Start = true,
                Cookie = cookie,
                Referer = referer,
                Headers = headers,
                Mirrors = mirrors,
                Posts = posts,
                AudioUrl = audio,
                StartAt = startAt,
                RepeatMinutes = repeatMinutes
            };
            var task = _manager.Add(request);
            if (task == null)
                return (400, Error("cannot start task"));
            return (200, JsonSerializer.Serialize(new { ok = true, id = task.Id }));
        }

        if (path == "/api/tasks")
        {
            var tasks = _manager.Snapshot();
            var sb = new StringBuilder("{\"ok\":true,\"tasks\":[");
            for (int i = 0; i < tasks.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(TaskJson(tasks[i]));
            }
            sb.Append("]}");
            return (200, sb.ToString());
        }

        const string prefix = "/api/tasks/";
        if (path.StartsWith(prefix, StringComparison.Ordinal))
        {
            string rest = path.Substring(prefix.Length);
            string idPart = rest;
            string action = "";
            int slash = rest.IndexOf('/');
            if (slash >= 0)
            {
                idPart = rest.Substring(0, slash);
                action = rest.Substring(slash + 1).Trim('/');
            }
            if (!int.TryParse(idPart, out int id) || id <= 0)
                return (400, Error("invalid task id"));

            var tasks = _manager.Snapshot();
            var task = tasks.FirstOrDefault(t => t.Id == id);
            if (task == null)
                return (404, Error("task not found"));

            if (action == "cancel")
            {
                _manager.Cancel(task);
                return (200, "{\"ok\":true}");
            }
            if (action == "pause")
            {
                _manager.Pause(task);
                return (200, "{\"ok\":true}");
            }
            if (action == "resume")
            {
                if (task.State is TaskState.Running or TaskState.Queued or TaskState.Done)
                    return (409, Error("task cannot resume"));
                _manager.Resume(task);
                return (200, "{\"ok\":true}");
            }
            if (action.Length == 0)
                return (200, "{\"ok\":true,\"task\":" + TaskJson(task) + "}");
            return (404, Error("not found"));
        }

        return (404, Error("not found"));
    }


    private static string FilesJson(ResolveResult resolved)
    {
        var sb = new StringBuilder("{\"ok\":true");
        if (!string.IsNullOrEmpty(resolved.Note))
            sb.Append(",\"note\":").Append(JsonSerializer.Serialize(resolved.Note));
        sb.Append(",\"files\":[");
        for (int i = 0; i < resolved.Files.Count; i++)
        {
            if (i > 0) sb.Append(',');
            var f = resolved.Files[i];
            sb.Append(JsonSerializer.Serialize(new
            {
                url = f.Url,
                name = f.FileName,
                size = f.Size,
                referer = f.Referer,
                cookie = f.Cookie,
                userAgent = f.UserAgent,
                audio = f.AudioUrl,
                pending = f.Pending,
                cleanup = f.Cleanup
            }));
        }
        sb.Append("]}");
        return sb.ToString();
    }


    private static string TaskJson(TaskItem t)
    {
        return JsonSerializer.Serialize(new
        {
            id = t.Id,
            url = t.Url,
            state = StateName(t.State),
            done = (long)t.Done,
            total = (long)t.Total,
            speed = (long)t.Speed,
            eta = (long)t.Eta.TotalSeconds,
            seconds = Math.Round(t.Seconds, 2),
            name = t.Name,
            output = t.OutputPath,
            sha256 = t.Sha256,
            message = t.Message
        });
    }

    private static string StateName(TaskState state) => state switch
    {
        TaskState.Queued => "queued",
        TaskState.Running => "running",
        TaskState.Paused => "paused",
        TaskState.Done => "done",
        TaskState.Error => "error",
        TaskState.Cancelled => "cancelled",
        _ => "unknown"
    };

    private static Dictionary<string, List<string>> ParseQuery(string query)
    {
        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(query)) return map;
        foreach (var part in query.Split('&'))
        {
            if (part.Length == 0) continue;
            int eq = part.IndexOf('=');
            string key = eq >= 0 ? part.Substring(0, eq) : part;
            string value = eq >= 0 ? part.Substring(eq + 1) : "";
            key = WebUtility.UrlDecode(key);
            value = WebUtility.UrlDecode(value);
            if (!map.TryGetValue(key, out var list))
            {
                list = new List<string>();
                map[key] = list;
            }
            list.Add(value);
        }
        return map;
    }

    private static string GetParam(Dictionary<string, List<string>> q, string key)
    {
        return q.TryGetValue(key, out var list) && list.Count > 0 ? list[0] : "";
    }

    private static List<string> Multi(Dictionary<string, List<string>> q, string key)
    {
        return q.TryGetValue(key, out var list) ? list : new List<string>();
    }

    private static string SanitizeHeaderLine(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string line = raw.Replace("\r", "").Replace("\n", "").Trim();
        int colon = line.IndexOf(':');
        if (colon <= 0) return "";
        string name = line.Substring(0, colon).Trim();
        if (name.Length == 0 || name.Length > 64) return "";
        foreach (char c in name)
        {
            if (c <= 32 || c >= 127) return "";
        }
        return line.Length > 16384 ? line.Substring(0, 16384) : line;
    }

    private static string SanitizeHeaderValue(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        raw = raw.Replace("\r", "").Replace("\n", "");
        return raw.Length > 16384 ? raw.Substring(0, 16384) : raw;
    }

    private static bool Truthy(string value) =>
        value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("on", StringComparison.OrdinalIgnoreCase);

    private static string Error(string message) =>
        JsonSerializer.Serialize(new { ok = false, error = message });

    private static async Task WriteAsync(NetworkStream stream, int status, string body)
    {
        byte[] payload = Encoding.UTF8.GetBytes(body ?? "");
        string reason = status switch
        {
            200 => "OK",
            204 => "No Content",
            400 => "Bad Request",
            401 => "Unauthorized",
            403 => "Forbidden",
            404 => "Not Found",
            405 => "Method Not Allowed",
            409 => "Conflict",
            413 => "Payload Too Large",
            414 => "URI Too Long",
            _ => "Error"
        };
        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n");
        sb.Append("Content-Type: application/json; charset=utf-8\r\n");
        sb.Append("Content-Length: ").Append(payload.Length).Append("\r\n");
        sb.Append("Cache-Control: no-store\r\n");
        string cors = CorsOrigin.Value ?? "*";
        sb.Append("Access-Control-Allow-Origin: ").Append(cors).Append("\r\n");
        if (cors != "*") sb.Append("Vary: Origin\r\n");
        sb.Append("Access-Control-Allow-Methods: GET, OPTIONS\r\n");
        sb.Append("Access-Control-Allow-Headers: *\r\n");
        sb.Append("Access-Control-Allow-Private-Network: true\r\n");
        sb.Append("Connection: close\r\n\r\n");
        byte[] head = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(head);
        if (payload.Length > 0) await stream.WriteAsync(payload);
        await stream.FlushAsync();
    }
}
