using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Lensing.App;

public sealed record YtDlpInfo(string Version, string Source);

/// <summary>
/// yt-dlp 的一键检测 / 安装 / 更新，以及不依赖 Python 的原生运行器。
/// 查找顺序：LENSING_YTDLP 环境变量 → 程序目录 extractors\yt-dlp.exe → PATH 的 yt-dlp.exe →
/// py -3 -m yt_dlp → python -m yt_dlp。安装/更新把官方 yt-dlp.exe 下载到 extractors\yt-dlp.exe。
/// </summary>
public static class YtDlp
{
    public const string DownloadUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
    private const int TimeoutSeconds = 120;
    private const string DefaultUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36";

    public static string ManagedPath => Path.Combine(CoreEnv.AppDir, "extractors", "yt-dlp.exe");

    public static string[]? ResolveTool()
    {
        foreach (var argv in Candidates()) return argv;
        return null;
    }

    private static IEnumerable<string[]> Candidates()
    {
        string env = (Environment.GetEnvironmentVariable("LENSING_YTDLP") ?? "").Trim();
        if (env.Length > 0)
        {
            var fromEnv = Resolver.SplitCommandLine(env);
            if (fromEnv.Count > 0) yield return fromEnv.ToArray();
        }
        if (File.Exists(ManagedPath)) yield return new[] { ManagedPath };
        string? onPath = FindOnPath("yt-dlp.exe");
        if (onPath != null) yield return new[] { onPath };
        if (Resolver.OnPath("py.exe")) yield return new[] { "py", "-3", "-m", "yt_dlp" };
        if (Resolver.OnPath("python.exe")) yield return new[] { "python", "-m", "yt_dlp" };
    }

    private static string SourceOf(string[] argv)
    {
        string first = argv[0];
        string name = Path.GetFileNameWithoutExtension(first).ToLowerInvariant();
        try
        {
            if (string.Equals(Path.GetFullPath(first), Path.GetFullPath(ManagedPath), StringComparison.OrdinalIgnoreCase))
                return "app";
        }
        catch { }
        if (name == "py" || name.StartsWith("python", StringComparison.Ordinal)) return "Python";
        string env = (Environment.GetEnvironmentVariable("LENSING_YTDLP") ?? "").Trim();
        if (env.Length > 0)
        {
            var fromEnv = Resolver.SplitCommandLine(env);
            try
            {
                if (fromEnv.Count > 0 &&
                    string.Equals(Path.GetFullPath(fromEnv[0]), Path.GetFullPath(first), StringComparison.OrdinalIgnoreCase))
                    return "env";
            }
            catch { }
        }
        return "PATH";
    }

    /// <summary>检测 yt-dlp 是否可用（逐个候选运行 --version）；返回版本号与来源（app / PATH / Python / env）。</summary>
    public static async Task<YtDlpInfo?> ProbeAsync(CancellationToken ct = default)
    {
        foreach (var argv in Candidates())
        {
            var run = await RunAsync(argv, new[] { "--version" }, null, ct, 10);
            if (!run.Ok || string.IsNullOrWhiteSpace(run.Stdout)) continue;
            string version = FirstLine(run.Stdout);
            if (version.Length == 0) continue;
            return new YtDlpInfo(version, SourceOf(argv));
        }
        return null;
    }

    /// <summary>下载官方 yt-dlp.exe 到程序目录的 extractors\yt-dlp.exe（安装或更新）。</summary>
    public static async Task<(bool Ok, string Version, string Error)> InstallOrUpdateAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        string url = (Environment.GetEnvironmentVariable("LENSING_YTDLP_URL") ?? "").Trim();
        if (url.Length == 0) url = DownloadUrl;
        string target = ManagedPath;
        string dir = Path.GetDirectoryName(target) ?? CoreEnv.AppDir;
        string tmp = target + ".download";
        try
        {
            Directory.CreateDirectory(dir);
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            progress?.Report("downloading");
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("Lensing/" + CoreEnv.Version);
                using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!resp.IsSuccessStatusCode)
                    return (false, "", "HTTP " + (int)resp.StatusCode + " " + resp.ReasonPhrase);
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true);
                byte[] buffer = new byte[1 << 16];
                int n;
                while ((n = await src.ReadAsync(buffer, ct)) > 0)
                    await dst.WriteAsync(buffer.AsMemory(0, n), ct);
            }
            if (!File.Exists(tmp) || new FileInfo(tmp).Length < 1024)
                return (false, "", "下载的文件为空");
            var probe = await RunAsync(new[] { tmp }, new[] { "--version" }, null, ct, 30);
            string version = probe.Ok ? FirstLine(probe.Stdout) : "";
            if (!probe.Ok || version.Length == 0)
                return (false, "", "下载的文件无法运行（可能不是有效的 yt-dlp.exe）" +
                                   (probe.Error.Length > 0 ? "：" + probe.Error : ""));
            File.Move(tmp, target, true);
            progress?.Report("installed");
            return (true, version, "");
        }
        catch (OperationCanceledException) { return (false, "", "已取消"); }
        catch (Exception ex) { return (false, "", ex.Message); }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }

    /// <summary>不依赖 Python 包装器的 yt-dlp 提取：运行 yt-dlp -J 并选出视频/音频直链。</summary>
    public static async Task<ResolveResult> ExtractAsync(string url, string cookie, string userAgent,
        string? proxy, CancellationToken ct)
    {
        var result = new ResolveResult();
        var tool = ResolveTool();
        if (tool == null)
        {
            result.Error = "未找到 yt-dlp：在 设置 → 连接 点「安装 yt-dlp」，或运行 py -m pip install -U yt-dlp";
            return result;
        }
        var args = new List<string> { "-J", "--no-warnings", "--no-playlist" };
        if (!string.IsNullOrWhiteSpace(proxy)) { args.Add("--proxy"); args.Add(proxy); }
        args.Add(url);
        var run = await RunAsync(tool, args.ToArray(), proxy, ct, TimeoutSeconds);
        if (run.Error.Length > 0) { result.Error = run.Error; return result; }
        if (!run.Ok) { result.Error = DescribeFailure(run.Stderr); return result; }
        try
        {
            using var doc = JsonDocument.Parse(run.Stdout);
            FillFromJson(doc.RootElement, cookie, result);
        }
        catch (Exception ex)
        {
            result.Error = "yt-dlp 输出不是 JSON：" + ex.Message;
        }
        return result;
    }

    internal static string DescribeFailure(string stderr)
    {
        string text = stderr ?? "";
        var lines = text.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        string last = lines.Count > 0 ? lines[^1] : "yt-dlp 失败";
        string lower = text.ToLowerInvariant();
        if (lower.Contains("unsupported url") || lower.Contains("is not a valid url"))
            return "yt-dlp 不支持该链接（Unsupported URL）";
        if (lower.Contains("no module named yt_dlp") || lower.Contains("no module named 'yt_dlp'"))
            return "yt-dlp 未安装（找不到 yt_dlp 模块）：在 设置 → 连接 点「安装 yt-dlp」";
        if (lower.Contains("not a bot") || lower.Contains("sign in to confirm") || lower.Contains("cookies"))
            return "站点要求登录或人机验证：请在浏览器登录后再试或升级 yt-dlp（" + Clip(last, 120) + "）";
        if (lower.Contains("private video") || lower.Contains("video unavailable") ||
            lower.Contains("this video is unavailable") || lower.Contains("has been removed"))
            return "视频不可用（可能已删除、私密或受区域限制）";
        if (lower.Contains("geo restrict") || lower.Contains("not available in your country"))
            return "该视频有区域限制，当前网络无法访问";
        if (lower.Contains("403") || lower.Contains("forbidden"))
            return "站点拒绝访问（HTTP 403）：可尝试升级 yt-dlp 或填写代理/Cookie";
        if (lower.Contains("timed out") || lower.Contains("timeout") || lower.Contains("getaddrinfo") ||
            lower.Contains("unable to download webpage") || lower.Contains("connection") || lower.Contains("proxy"))
            return "网络无法访问该站点：请检查代理设置（设置 → 连接）或网络连接（" + Clip(last, 120) + "）";
        return last;
    }

    private static void FillFromJson(JsonElement root, string cookie, ResolveResult result)
    {
        if (root.ValueKind != JsonValueKind.Object) { result.Error = "yt-dlp 没有返回媒体信息"; return; }
        var formats = new List<JsonElement>();
        if (root.TryGetProperty("formats", out var fa) && fa.ValueKind == JsonValueKind.Array)
            foreach (var f in fa.EnumerateArray())
                if (f.ValueKind == JsonValueKind.Object) formats.Add(f);
        var (video, audio) = Choose(formats);
        if (video == null) { result.Error = "yt-dlp 没有找到可下载的视频格式"; return; }

        string titleRaw = Str(root, "title");
        if (titleRaw.Length == 0) titleRaw = Str(root, "id");
        if (titleRaw.Length == 0) titleRaw = "video";
        string title = CleanName(titleRaw);
        string ext = Str(video.Value, "ext");
        if (ext.Length == 0) ext = "mp4";
        if (ext.Equals("mhtml", StringComparison.OrdinalIgnoreCase) || ext.Equals("none", StringComparison.OrdinalIgnoreCase))
            ext = "mp4";
        string name = title + (ext.Equals("mp4", StringComparison.OrdinalIgnoreCase) ? ".mp4" : "." + ext);
        string audioUrl = audio.HasValue ? Str(audio.Value, "url") : "";
        double totalSize = SizeOf(video.Value) + (audio.HasValue ? SizeOf(audio.Value) : 0);

        string referer = "", ua = "", headerCookie = "";
        if (video.Value.TryGetProperty("http_headers", out var hh) && hh.ValueKind == JsonValueKind.Object)
        {
            referer = Str(hh, "Referer");
            if (referer.Length == 0) referer = Str(hh, "referer");
            ua = Str(hh, "User-Agent");
            if (ua.Length == 0) ua = Str(hh, "user-agent");
            headerCookie = Str(hh, "Cookie");
            if (headerCookie.Length == 0) headerCookie = Str(hh, "cookie");
        }
        if (referer.Length == 0) referer = "https://www.youtube.com/";
        if (ua.Length == 0) ua = DefaultUserAgent;
        string outCookie = string.IsNullOrEmpty(cookie) ? headerCookie : cookie;

        static string Clean(string x) => (x ?? "").Replace("\t", " ").Replace("\r", "").Replace("\n", "");
        result.Handled = true;
        result.Files.Add(new ResolvedFile
        {
            Url = Clean(Str(video.Value, "url")),
            FileName = Clean(name),
            Size = (long)Math.Round(totalSize),
            Referer = Clean(referer),
            Cookie = Clean(outCookie),
            UserAgent = Clean(ua),
            AudioUrl = Clean(audioUrl)
        });
        string fid = Str(video.Value, "format_id");
        string note = "yt-dlp：" + (fid.Length > 0 ? fid : "?");
        double height = Num(video.Value, "height");
        if (height > 0) note += " " + ((int)height) + "p";
        if (audio.HasValue)
        {
            string aid = Str(audio.Value, "format_id");
            note += " + 音频 " + (aid.Length > 0 ? aid : "?");
        }
        result.Note = note;
    }

    private static (JsonElement? Video, JsonElement? Audio) Choose(List<JsonElement> formats)
    {
        JsonElement? bestCombined = null;
        (int, int, double, double, double, int) bestCombinedRank = default;
        bool hasCombined = false;
        JsonElement? bestVideo = null;
        (int, int, double, double, double, int) bestVideoRank = default;
        bool hasVideo = false;
        JsonElement? bestAudio = null;
        (int, int, double, double) bestAudioRank = default;
        bool hasAudio = false;
        foreach (var f in formats)
        {
            string url = Str(f, "url");
            if (url.Length == 0) continue;
            string? v = Codec(f, "vcodec");
            string? a = Codec(f, "acodec");
            bool vOk = v != null && v != "none";
            bool aOk = a != null && a != "none";
            int direct = Direct(f) ? 1 : 0;
            if (vOk && aOk)
            {
                var rank = (direct, Str(f, "ext") == "mp4" ? 1 : 0, Num(f, "height"), Num(f, "tbr"), Num(f, "abr"), 1);
                if (!hasCombined || rank.CompareTo(bestCombinedRank) > 0)
                { bestCombined = f; bestCombinedRank = rank; hasCombined = true; }
            }
            else if (vOk && !aOk)
            {
                var rank = (direct, Str(f, "ext") == "mp4" ? 1 : 0, Num(f, "height"), Num(f, "tbr"), Num(f, "abr"), 0);
                if (!hasVideo || rank.CompareTo(bestVideoRank) > 0)
                { bestVideo = f; bestVideoRank = rank; hasVideo = true; }
            }
            else if (aOk && !vOk)
            {
                var rank = (direct, Str(f, "ext") == "m4a" ? 1 : 0, Num(f, "abr"), Num(f, "filesize"));
                if (!hasAudio || rank.CompareTo(bestAudioRank) > 0)
                { bestAudio = f; bestAudioRank = rank; hasAudio = true; }
            }
        }
        if (hasCombined) return (bestCombined, null);
        if (hasVideo) return (bestVideo, hasAudio ? bestAudio : null);
        foreach (var f in formats)
            if (Str(f, "url").Length > 0) return (f, null);
        return (null, null);
    }

    private static string? Codec(JsonElement f, string name)
    {
        if (!f.TryGetProperty(name, out var p)) return null;
        if (p.ValueKind == JsonValueKind.Null) return null;
        return p.ValueKind == JsonValueKind.String ? (p.GetString() ?? "") : p.ToString();
    }

    private static string Str(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var p)) return "";
        return p.ValueKind switch
        {
            JsonValueKind.String => p.GetString() ?? "",
            JsonValueKind.Number => p.GetRawText(),
            JsonValueKind.True => "True",
            _ => ""
        };
    }

    private static double Num(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var p)) return 0;
        if (p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out double d)) return d;
        if (p.ValueKind == JsonValueKind.String &&
            double.TryParse(p.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double s)) return s;
        return 0;
    }

    private static bool Direct(JsonElement f)
    {
        string protocol = Str(f, "protocol").ToLowerInvariant();
        return protocol.Length == 0 || protocol == "https" || protocol == "http";
    }

    private static double SizeOf(JsonElement f)
    {
        double v = Num(f, "filesize");
        if (v <= 0) v = Num(f, "filesize_approx");
        return v > 0 ? Math.Floor(v) : 0;
    }

    private static string CleanName(string name)
    {
        var sb = new StringBuilder();
        foreach (char c in name ?? "")
        {
            if (c < 0x20 || c == 0x7f) continue;
            sb.Append(c == '/' || c == '\\' ? '_' : c);
        }
        string text = sb.ToString().Trim();
        if (text.Length > 150) text = text.Substring(0, 150);
        return text.Length == 0 ? "video" : text;
    }

    private sealed record RunResult(bool Ok, string Stdout, string Stderr, string Error);

    private static async Task<RunResult> RunAsync(string[] argv, string[] args, string? proxy,
        CancellationToken ct, int timeoutSeconds)
    {
        var psi = new ProcessStartInfo
        {
            FileName = argv[0],
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            WorkingDirectory = CoreEnv.AppDir
        };
        for (int i = 1; i < argv.Length; i++) psi.ArgumentList.Add(argv[i]);
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (!string.IsNullOrWhiteSpace(proxy))
        {
            psi.Environment["HTTP_PROXY"] = proxy;
            psi.Environment["HTTPS_PROXY"] = proxy;
            psi.Environment["LENSING_PROXY"] = proxy;
        }
        Process? proc;
        try { proc = Process.Start(psi); }
        catch (Exception ex) { return new RunResult(false, "", "", "无法启动 yt-dlp：" + ex.Message); }
        if (proc == null) return new RunResult(false, "", "", "无法启动 yt-dlp");
        using (proc)
        {
            try { proc.StandardInput.Close(); } catch { }
            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            try
            {
                await proc.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(true); } catch { }
                try { await Task.WhenAll(outTask, errTask).WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
                if (ct.IsCancellationRequested) return new RunResult(false, "", "", "已取消");
                return new RunResult(false, "", "", "yt-dlp 超时（" + timeoutSeconds + " 秒）");
            }
            string stdout = await outTask;
            string stderr = await errTask;
            return new RunResult(proc.ExitCode == 0, stdout, stderr, "");
        }
    }

    private static string? FindOnPath(string exe)
    {
        try
        {
            string? pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string raw in pathVar.Split(Path.PathSeparator))
            {
                string dir = raw.Trim().Trim('"');
                if (dir.Length == 0) continue;
                try
                {
                    string candidate = Path.Combine(dir, exe);
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
        }
        catch { }
        return null;
    }

    private static string FirstLine(string text) =>
        (text ?? "").Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";

    private static string Clip(string text, int max) =>
        text.Length <= max ? text : text.Substring(0, max) + "…";
}
