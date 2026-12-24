using System.Diagnostics;
using System.Globalization;
using System.Text;
using Lensing.App;

namespace Lensing.Cli;

/// <summary>Lensing 命令行（C# 版，复用 Lensing.Core 的下载引擎 / 解析器 / API 服务器）。</summary>
internal static class Program
{
    private static void Out(string s) => Console.WriteLine(s);
    private static void Err(string s) => Console.Error.WriteLine(s);
    private static void LN(string s) => Console.WriteLine("[Lensing] " + s);

    private static void PrintUsage()
    {
        Out("Lensing " + CoreEnv.Version + " - multi-connection segmented downloader");
        Out("Platform: Windows 10/11 x64 (win64)");
        Out("");
        Out("Usage:");
        Out("  lensing <url> [options]");
        Out("  lensing grab <url> [--depth <n>] [--accept <ext,ext|*>] [--dir <path>]");
        Out("  lensing resolve <url> [--cookie <c>] [--password <p>] [--resolver <cmd>]");
        Out("  lensing serve [--port <n>] [--dir <path>] [download defaults]");
        Out("  lensing diag [-o <file.zip>]   # export a sanitized diagnostics bundle");
        Out("  lensing extractor [status|install]   # check or install/update yt-dlp");
        Out("  lensing repo <repo-url> [--download] [--only <substr>] [--dir <path>]   # HuggingFace / ModelScope model files");
        Out("  lensing \"https://host/img_[001-200].png\"   # wildcard batch");
        Out("");
        Out("  Site grabber: `lensing grab --help` for depth/rules/size filters.");
        Out("  FTP/FTPS: `lensing ftp://user:pass@host/path` or ftps:// (implicit TLS);");
        Out("  downloaded through the system curl (Schannel), with --user and resume.");
        Out("");
        Out("Options:");
        Out("  -o, --output <file>      Output path (default: file name from URL)");
        Out("  -t, --threads <n>        Parallel connections, 1-64 (default 8)");
        Out("      --threads-min <n>    Adaptive connections: start at n (1-64, with --threads-max)");
        Out("      --threads-max <n>    Grow up to n when throughput rises");
        Out("  -c, --chunk-size <KiB>   Chunk size in KiB, 16-65536 (default: auto)");
        Out("      --retries <n>        Retries per chunk, 0-20 (default 5)");
        Out("      --limit <KiB/s>      Global speed cap for this task, 0 = off");
        Out("      --http2-pool <mode>  HTTP/2 multi-TCP pool: auto (default) | off | N (2-16 TCP conns)");
        Out("      --http2-window-kib <n> HTTP/2 initial stream window KiB (default 1024 = 1 MiB)");
        Out("      --proxy <spec>       HTTP proxy host:port, or socks5://[user:pass@]host:port");
        Out("      --cookie \"a=b; c=d\"  Cookie header for the request");
        Out("      --user <user:pass>   Basic/Digest/NTLM login for the server");
        Out("      --on-complete <act>  After success: shutdown | sleep | run:<command>");
        Out("      --resolve            Decode a netdisk share link with the resolver, then");
        Out("                           download every returned file");
        Out("      --resolve-only       Only list the resolved files (implies --resolve)");
        Out("      --resolver <cmd>     Resolver command (default: resolvers\\resolve.py next to the exe)");
        Out("      --password <p>       Share password passed to the resolver");
        Out("      --mirror <url>       Extra mirror of the same file, repeatable");
        Out("      --post <action>      After success (repeatable): extract-audio | remux:mp4|mkv |");
        Out("                           transcode:mp4|mkv | archive | scan");
        Out("      --finalize-mp4       Remux media output (.ts/.mkv/...) to MP4 with ffmpeg; keeps the original on failure");
        Out("      --expect-sha256 <h>  Verify the SHA-256 of the result");
        Out("      --header \"K: V\"      Extra request header (repeatable, e.g. Referer)");
        Out("  -f, --force              Overwrite existing file / restart fresh");
        Out("      --auto-rename        On a name collision append \" (n)\" instead of failing");
        Out("  -q, --quiet              Hide live progress");
        Out("  -h, --help               Show this help");
        Out("      --check-update       Check GitHub for a newer release (exit 10 if found)");
        Out("      --update             Download and apply the latest release");
        Out("");
        Out("Media streams (auto-detected from the URL/content type):");
        Out("  HLS .m3u8 and DASH .mpd download their segments with <threads> parallel");
        Out("  connections, keep finished segments in <output>.lensing-hls / .lensing-dash and resume there.");
        Out("");
        Out("Serve mode (browser integration):");
        Out("      --port <n>           Local API port (default 8765, loopback only)");
        Out("      --dir <path>         Download directory (default: %USERPROFILE%\\Downloads)");
        Out("      --token <text>       Require token=<text> on every API call");
        Out("      --limit <KiB/s>      Default speed cap for API tasks, 0 = off");
        Out("  API: /api/ping, /api/probe, /api/download, /api/tasks, /api/tasks/<id>, .../cancel");
        Out("");
        Out("Exit codes:");
        Out("  0 ok   1 local error   2 output/state conflict   3 sha256 mismatch");
        Out("  5 network/server error   6 media protocol/segment error");
        Out("  10 update available   130 interrupted");
    }

    private static void PrintGrabUsage()
    {
        Out("Usage:");
        Out("  lensing grab <url> [options]");
        Out("      --depth <n>          Link-follow depth for HTML pages (default 1, 0 = start page only)");
        Out("      --accept <ext,..|*>  File types to download (default: archives/media/docs); * = all");
        Out("      --reject <ext,..>    Never download these extensions");
        Out("      --min-size <n[K|M]>  Skip files smaller than this (needs a probe)");
        Out("      --max-size <n[K|M]>  Skip files larger than this");
        Out("      --max-pages <n>      Stop after crawling n HTML pages (default 100)");
        Out("      --max-files <n>      Stop after finding n files (default 200)");
        Out("      --any-host           Follow links to other hosts (default: same host only)");
        Out("      --dir <path>         Output root (default: current directory)");
        Out("      --proxy, --cookie, --header, --user, -f/--force (overwrite), -q/--quiet");
        Out("Files are mirrored as <dir>/<host>/<url path>; existing files are skipped unless -f.");
    }

    private static int Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
        }
        catch { }
        Loc.Initialize("zh");
        try
        {
            if (args.Length >= 1 && args[0] == "grab")
                return RunGrabAsync(args.Skip(1).ToArray()).GetAwaiter().GetResult();
            if (args.Length >= 1 && args[0] == "diag")
                return RunDiag(args.Skip(1).ToArray());
            if (args.Length >= 1 && args[0] == "extractor")
                return RunExtractorAsync(args.Skip(1).ToArray()).GetAwaiter().GetResult();
            if (args.Length >= 1 && args[0] == "repo")
                return RunRepoAsync(args.Skip(1).ToArray()).GetAwaiter().GetResult();
            return RunAsync(args).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Err("[Lensing] ERROR: " + ex.Message);
            return 1;
        }
    }

    private static int RunDiag(string[] args)
    {
        string? output = null;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "-o":
                case "--output":
                    if (i + 1 >= args.Length)
                    {
                        Err("[Lensing] ERROR: missing value for " + args[i]);
                        return 1;
                    }
                    output = args[++i];
                    break;
                case "-h":
                case "--help":
                    Out("Usage: lensing diag [-o <file.zip>]");
                    Out("  Exports a sanitized diagnostics bundle: app/runtime info, redacted settings,");
                    Out("  saved tasks, SQLite schema/integrity check, recent structured logs.");
                    Out("  Default output: <Downloads>\\Lensing-diagnostics-<version>-<time>.zip");
                    return 0;
                default:
                    Err("[Lensing] ERROR: unknown diag option: " + args[i]);
                    return 1;
            }
        }
        AppLog.Init(CoreEnv.AppDir);
        // 让诊断包反映真实配置：顺带触发一次旧 ini / 任务文件的迁移（与 GUI 首次启动相同）。
        try { CoreEnv.Config = Settings.Load(); } catch (Exception ex) { AppLog.Warn("diag", "settings: " + ex.Message, ex); }
        try { _ = TaskStore.Load(); } catch (Exception ex) { AppLog.Warn("diag", "tasks: " + ex.Message, ex); }
        string path = Diagnostics.Export(output);
        Out("diagnostics: " + path + " (" + new FileInfo(path).Length + " bytes)");
        return 0;
    }

    private static async Task<int> RunExtractorAsync(string[] args)
    {
        string action = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
        if (action == "-h" || action == "--help")
        {
            Out("Usage: lensing extractor [status|install]");
            Out("  status   Show whether yt-dlp is available (version and where it was found)");
            Out("  install  Download/update the official yt-dlp.exe into <app>\\extractors");
            return 0;
        }
        if (action == "status")
        {
            var info = await YtDlp.ProbeAsync();
            if (info == null)
            {
                Out("yt-dlp: not found (run 'lensing extractor install' or set LENSING_YTDLP)");
                return 1;
            }
            Out("yt-dlp: " + info.Version + " (" + info.Source + ")");
            return 0;
        }
        if (action == "install" || action == "update")
        {
            var (ok, version, error) = await YtDlp.InstallOrUpdateAsync();
            if (!ok)
            {
                Err("[Lensing] ERROR: yt-dlp install failed: " + error);
                return 1;
            }
            Out("yt-dlp installed: " + version + " -> " + YtDlp.ManagedPath);
            return 0;
        }
        Err("[Lensing] ERROR: unknown extractor action: " + action);
        return 1;
    }

    private static async Task<int> RunRepoAsync(string[] args)
    {
        string url = "";
        bool download = false, force = false;
        string dir = Directory.GetCurrentDirectory();
        int threads = DownloadLimits.DefaultThreads;
        var only = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            switch (a)
            {
                case "-h":
                case "--help":
                    Out("Usage: lensing repo <repo-url> [options]");
                    Out("  <repo-url>          https://huggingface.co/<owner>/<repo> or https://modelscope.cn/models/<owner>/<repo>");
                    Out("  --download, -d      Download the listed files (default: list only)");
                    Out("  --list              List files only (default)");
                    Out("  --only <substr>     Only files whose path contains <substr> (repeatable)");
                    Out("  --dir <path>        Output directory (default: current directory); repo subfolders are kept");
                    Out("  --threads <n>       Parallel connections per file, 1-64 (default 8)");
                    Out("  -f, --force         Re-download even if the file already exists");
                    return 0;
                case "--download":
                case "-d":
                case "--get":
                    download = true;
                    break;
                case "--list":
                    download = false;
                    break;
                case "--only":
                    if (i + 1 >= args.Length) { Err("[Lensing] ERROR: --only needs a value"); return 1; }
                    only.Add(args[++i]);
                    break;
                case "--dir":
                    if (i + 1 >= args.Length) { Err("[Lensing] ERROR: --dir needs a value"); return 1; }
                    dir = args[++i];
                    break;
                case "--threads":
                case "-t":
                    if (i + 1 >= args.Length) { Err("[Lensing] ERROR: --threads needs a value"); return 1; }
                    if (!int.TryParse(args[++i], out int th)) { Err("[Lensing] ERROR: invalid threads value"); return 1; }
                    threads = Math.Clamp(th, DownloadLimits.MinThreads, DownloadLimits.MaxThreads);
                    break;
                case "-f":
                case "--force":
                    force = true;
                    break;
                default:
                    if (a.StartsWith("-", StringComparison.Ordinal)) { Err("[Lensing] ERROR: unknown repo option " + a); return 1; }
                    if (url.Length > 0) { Err("[Lensing] ERROR: unexpected argument " + a); return 1; }
                    url = a;
                    break;
            }
        }
        if (url.Length == 0) { Err("[Lensing] ERROR: missing repo url"); return 1; }
        var listing = await ModelRepo.ListAsync(url, CancellationToken.None);
        if (!listing.Ok) { Err("[Lensing] ERROR: " + listing.Error); return 1; }
        long total = 0;
        foreach (var f in listing.Files) total += Math.Max(0, f.Size);
        if (!download)
        {
            foreach (var f in listing.Files)
                Out(f.Size.ToString().PadLeft(14) + "  " + (f.Sha256.Length > 0 ? f.Sha256 : new string('-', 64)) + "  " + f.Path);
            Out(listing.Files.Count + " files, " + Fmt.Bytes(total) + (listing.Note.Length > 0 ? "  · " + listing.Note : ""));
            return 0;
        }
        var selected = listing.Files.Where(f => only.Count == 0 ||
            only.Any(o => f.Path.IndexOf(o, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
        if (selected.Count == 0) { Err("[Lensing] ERROR: no files match --only"); return 1; }
        string outRoot = Path.GetFullPath(dir);
        Directory.CreateDirectory(outRoot);
        var engine = new DownloadEngine();
        foreach (var f in selected)
        {
            var parts = f.Path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (int k = 0; k < parts.Length; k++) parts[k] = DownloadEngine.CleanFileName(parts[k]);
            if (parts.Length == 0 || parts.Any(p => p.Length == 0 || p == "." || p == ".."))
            {
                Err("[Lensing] ERROR: bad file path in repo: " + f.Path);
                return 1;
            }
            string targetDir = Path.Combine(new[] { outRoot }.Concat(parts.Take(parts.Length - 1)).ToArray());
            string targetFile = Path.Combine(targetDir, parts[^1]);
            Directory.CreateDirectory(targetDir);
            bool hasState = Directory.Exists(targetFile + ".lensing");
            if (!force && !hasState && File.Exists(targetFile))
            {
                if (f.Sha256.Length > 0)
                {
                    if (string.Equals(DownloadEngine.HashFile(targetFile), f.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        LN("up to date (SHA-256 ok): " + f.Path);
                        continue;
                    }
                    try { File.Delete(targetFile); } catch { }
                }
                else
                {
                    LN("exists (no hash to verify, skipped; use --force): " + f.Path);
                    continue;
                }
            }
            var o = new DownloadOptions
            {
                Url = f.PrimaryUrl,
                Dir = targetDir,
                OutputPath = targetFile,
                ResumeOutput = true,
                Threads = threads,
                Force = force,
                Mirrors = f.MirrorUrl.Length > 0 ? new List<string> { f.MirrorUrl } : new List<string>(),
                EnforceExistsConflict = true,
                OnEvent = m => LN(m)
            };
            LN("repo: " + f.Path + " (" + Fmt.Bytes(f.Size) + ")");
            var result = await engine.DownloadAsync(o, null, CancellationToken.None);
            if (!result.Ok)
            {
                Err("[Lensing] ERROR: " + f.Path + ": " + result.Error);
                return result.ExitCode > 0 ? result.ExitCode : 1;
            }
            if (f.Sha256.Length > 0 && !string.Equals(result.Sha256, f.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                try { if (File.Exists(result.OutputPath)) File.Delete(result.OutputPath); } catch { }
                Err("[Lensing] ERROR: SHA-256 mismatch for " + f.Path + ": expected " + f.Sha256 + ", got " + result.Sha256);
                return 3;
            }
            Out((f.Sha256.Length > 0 ? "SHA-256 ok: " : "saved: ") + result.OutputPath);
        }
        return 0;
    }

    private static bool HasHttp(string u) =>
        u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        u.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static bool HasDownloadScheme(string u) =>
        HasHttp(u) || u.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase) ||
        u.StartsWith("ftps://", StringComparison.OrdinalIgnoreCase);

    private static int ParseInt(string? s, int def)
    {
        return int.TryParse((s ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : def;
    }

    private static long ParseSize(string? text)
    {
        string s = (text ?? "").Trim().ToUpperInvariant();
        if (s.Length == 0) return 0;
        long mul = 1;
        if (s.EndsWith("K", StringComparison.Ordinal)) { mul = 1024; s = s.Substring(0, s.Length - 1); }
        else if (s.EndsWith("M", StringComparison.Ordinal)) { mul = 1024 * 1024; s = s.Substring(0, s.Length - 1); }
        else if (s.EndsWith("G", StringComparison.Ordinal)) { mul = 1024L * 1024 * 1024; s = s.Substring(0, s.Length - 1); }
        return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) ? n * mul : 0;
    }

    private static async Task<int> RunGrabAsync(string[] a)
    {
        var o = new GrabOptions();
        for (int i = 0; i < a.Length; i++)
        {
            string arg = a[i];
            string key = arg;
            string inlineVal = "";
            bool hasInline = false;
            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                int eq = arg.IndexOf('=');
                if (eq > 2) { key = arg.Substring(0, eq); inlineVal = arg.Substring(eq + 1); hasInline = true; }
            }
            string? Take()
            {
                if (hasInline) return inlineVal;
                if (i + 1 < a.Length) return a[++i];
                return null;
            }
            switch (key)
            {
                case "-h":
                case "--help":
                    PrintGrabUsage();
                    return 0;
                case "--depth":
                    o.Depth = Math.Clamp(ParseInt(Take(), 1), 0, 10);
                    break;
                case "--max-pages":
                    o.MaxPages = Math.Clamp(ParseInt(Take(), 100), 1, 100000);
                    break;
                case "--max-files":
                    o.MaxFiles = Math.Clamp(ParseInt(Take(), 200), 1, 100000);
                    break;
                case "--accept":
                    foreach (var x in (Take() ?? "").Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                        o.Accept.Add(x.ToLowerInvariant());
                    break;
                case "--reject":
                    foreach (var x in (Take() ?? "").Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                        o.Reject.Add(x.ToLowerInvariant());
                    break;
                case "--min-size":
                    o.MinSize = ParseSize(Take());
                    break;
                case "--max-size":
                    o.MaxSize = ParseSize(Take());
                    break;
                case "--dir":
                    o.Dir = Take() ?? "";
                    break;
                case "--any-host":
                    o.AnyHost = true;
                    break;
                case "--proxy":
                    o.Proxy = Take() ?? "";
                    break;
                case "--cookie":
                    o.Cookie = Take() ?? "";
                    break;
                case "--user":
                {
                    string v = Take() ?? "";
                    int c = v.IndexOf(':');
                    if (c > 0) { o.AuthUser = v.Substring(0, c); o.AuthPass = v.Substring(c + 1); }
                    break;
                }
                case "--header":
                {
                    string v = Take() ?? "";
                    if (v.IndexOf(':') > 0) o.Headers.Add(v);
                    break;
                }
                case "-t":
                case "--threads":
                    o.Threads = Math.Clamp(ParseInt(Take(), 4), DownloadLimits.MinThreads, DownloadLimits.MaxThreads);
                    break;
                case "--limit":
                    o.LimitBytesPerSec = (long)Math.Clamp(ParseInt(Take(), 0), 0, 1024 * 1024) * 1024;
                    break;
                case "--retries":
                    o.Retries = Math.Clamp(ParseInt(Take(), 3), 0, 20);
                    break;
                case "-f":
                case "--force":
                    o.Force = true;
                    break;
                case "-q":
                case "--quiet":
                    o.Quiet = true;
                    break;
                default:
                    if (!key.StartsWith("-", StringComparison.Ordinal) && o.Url.Length == 0)
                        o.Url = arg;
                    else
                    {
                        Err("[grab] ERROR: unknown option " + key);
                        return 2;
                    }
                    break;
            }
        }
        if (o.Url.Length == 0)
        {
            PrintGrabUsage();
            return 2;
        }
        return await Grabber.RunAsync(o, s => Out(s), s => Err(s), CancellationToken.None);
    }

    private static async Task<int> RunAsync(string[] args)
    {
        string url = "";
        string output = "";
        int threads = 8, threadsMin = 0, threadsMax = 0, chunkKiB = 0, retries = 5, limitKiB = 0, http2Pool = -1, http2WindowKiB = 1024;
        string expectSha = "";
        bool force = false, quiet = false, autoRename = false, finalizeMp4 = false;
        string proxy = "", cookieVal = "", authUser = "", authPass = "", onComplete = "";
        var headers = new List<string>();
        var mirrors = new List<string>();
        var postSteps = new List<PostProcess.Step>();
        bool serveMode = false, resolveShare = false, resolveOnly = false;
        string resolverCmd = "", sharePassword = "";
        bool checkUpdate = false, applyUpdate = false;
        int servePort = 8765;
        string serveDir = "", apiToken = "";
        int startIndex = 0;
        if (args.Length >= 1 && args[0] == "resolve")
        {
            resolveShare = resolveOnly = true;
            startIndex = 1;
        }

        for (int i = startIndex; i < args.Length; i++)
        {
            string arg = args[i];
            string key = arg;
            string inlineVal = "";
            bool hasInline = false;
            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                int eq = arg.IndexOf('=');
                if (eq > 2) { key = arg.Substring(0, eq); inlineVal = arg.Substring(eq + 1); hasInline = true; }
            }
            string? Take()
            {
                if (hasInline) return inlineVal;
                if (i + 1 < args.Length) return args[++i];
                return null;
            }
            switch (key)
            {
                case "--check-update": checkUpdate = true; break;
                case "--update": applyUpdate = true; break;
                case "-h":
                case "--help": PrintUsage(); return 0;
                case "-o":
                case "--output":
                {
                    string? v = Take();
                    if (v == null) { Err("[Lensing] ERROR: " + key + " needs a value"); return 1; }
                    output = v;
                    break;
                }
                case "-t":
                case "--threads":
                {
                    string? v = Take();
                    if (v == null) { Err("[Lensing] ERROR: " + key + " needs a value"); return 1; }
                    threads = Math.Clamp(ParseInt(v, 8), DownloadLimits.MinThreads, DownloadLimits.MaxThreads);
                    break;
                }
                case "--threads-min":
                {
                    string? v = Take();
                    if (v == null) { Err("[Lensing] ERROR: " + key + " needs a value"); return 1; }
                    threadsMin = Math.Clamp(ParseInt(v, 0), DownloadLimits.MinThreads, DownloadLimits.MaxThreads);
                    break;
                }
                case "--threads-max":
                {
                    string? v = Take();
                    if (v == null) { Err("[Lensing] ERROR: " + key + " needs a value"); return 1; }
                    threadsMax = Math.Clamp(ParseInt(v, 0), DownloadLimits.MinThreads, DownloadLimits.MaxThreads);
                    break;
                }
                case "-c":
                case "--chunk-size":
                {
                    string? v = Take();
                    if (v == null) { Err("[Lensing] ERROR: " + key + " needs a value"); return 1; }
                    chunkKiB = Math.Clamp(ParseInt(v, 0), 0, 65536);
                    break;
                }
                case "--retries":
                {
                    string? v = Take();
                    if (v == null) { Err("[Lensing] ERROR: " + key + " needs a value"); return 1; }
                    retries = Math.Clamp(ParseInt(v, 5), 0, 20);
                    break;
                }
                case "--limit":
                {
                    string? v = Take();
                    if (v == null) { Err("[Lensing] ERROR: " + key + " needs a value"); return 1; }
                    limitKiB = Math.Clamp(ParseInt(v, 0), 0, 1024 * 1024);
                    break;
                }
                case "--http2-pool":
                {
                    string? v = Take();
                    if (v == null) { Err("[Lensing] ERROR: --http2-pool expects auto, off, or an integer 1-16"); return 1; }
                    string m = v.Trim().ToLowerInvariant();
                    if (m == "auto") http2Pool = -1;
                    else if (m == "off" || m == "0" || m == "1") http2Pool = 0;
                    else if (int.TryParse(m, NumberStyles.Integer, CultureInfo.InvariantCulture, out int k) && k >= 1 && k <= 16)
                        http2Pool = k <= 1 ? 0 : k;
                    else { Err("[Lensing] ERROR: --http2-pool expects auto, off, or an integer 1-16"); return 1; }
                    break;
                }
                case "--http2-window-kib":
                {
                    string? v = Take();
                    if (v == null || !int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int wk) ||
                        wk < 64 || wk > 32768)
                    {
                        Err("[Lensing] ERROR: --http2-window-kib expects an integer 64-32768 (KiB)");
                        return 1;
                    }
                    http2WindowKiB = wk;
                    break;
                }
                case "--proxy": { string? v = Take(); if (v == null) { Err("[Lensing] ERROR: --proxy needs a value"); return 1; } proxy = v; break; }
                case "--cookie":
                {
                    string? v = Take();
                    if (v == null) { Err("[Lensing] ERROR: --cookie needs a value"); return 1; }
                    if (v.Contains('\r') || v.Contains('\n')) { Err("[Lensing] ERROR: invalid cookie value"); return 1; }
                    cookieVal = v;
                    break;
                }
                case "--user":
                {
                    string? v = Take();
                    if (v == null || v.IndexOf(':') <= 0) { Err("[Lensing] ERROR: --user expects \"user:pass\""); return 1; }
                    int c = v.IndexOf(':');
                    authUser = v.Substring(0, c);
                    authPass = v.Substring(c + 1);
                    break;
                }
                case "--on-complete":
                {
                    string? v = Take();
                    if (v == null) { Err("[Lensing] ERROR: --on-complete needs a value"); return 1; }
                    bool ok = v == "shutdown" || v == "sleep" || (v.StartsWith("run:", StringComparison.Ordinal) && v.Length > 4);
                    if (!ok) { Err("[Lensing] ERROR: --on-complete expects shutdown | sleep | run:<cmd>"); return 1; }
                    onComplete = v;
                    break;
                }
                case "--resolve": resolveShare = true; break;
                case "--resolve-only": resolveShare = resolveOnly = true; break;
                case "--resolver": { string? v = Take(); if (v == null) { Err("[Lensing] ERROR: --resolver needs a value"); return 1; } resolverCmd = v; break; }
                case "--password": { string? v = Take(); if (v == null) { Err("[Lensing] ERROR: --password needs a value"); return 1; } sharePassword = v; break; }
                case "--mirror":
                {
                    string? v = Take();
                    if (v == null || !HasHttp(v)) { Err("[Lensing] ERROR: --mirror expects an http(s) URL"); return 1; }
                    mirrors.Add(v);
                    break;
                }
                case "--post":
                {
                    string? v = Take();
                    if (v == null) { Err("[Lensing] ERROR: --post needs a value"); return 1; }
                    if (!PostProcess.TryParse(v, out var step, out string perr)) { Err("[Lensing] ERROR: " + perr); return 1; }
                    postSteps.Add(step);
                    break;
                }
                case "--finalize-mp4": finalizeMp4 = true; break;
                case "--token":
                {
                    string? v = Take();
                    if (v == null || v.Contains('\r') || v.Contains('\n')) { Err("[Lensing] ERROR: invalid token"); return 1; }
                    apiToken = v;
                    break;
                }
                case "--expect-sha256": { string? v = Take(); if (v == null) { Err("[Lensing] ERROR: --expect-sha256 needs a value"); return 1; } expectSha = v.Trim().ToLowerInvariant(); break; }
                case "--header":
                {
                    string? v = Take();
                    if (v == null) { Err("[Lensing] ERROR: --header needs a value"); return 1; }
                    int c = v.IndexOf(':');
                    if (c <= 0 || v.Contains('\r') || v.Contains('\n')) { Err("[Lensing] ERROR: header must look like \"Name: value\""); return 1; }
                    headers.Add(v);
                    break;
                }
                case "--port": { string? v = Take(); if (v == null) { Err("[Lensing] ERROR: --port needs a value"); return 1; } servePort = Math.Clamp(ParseInt(v, 8765), 1, 65535); break; }
                case "--dir": { string? v = Take(); if (v == null) { Err("[Lensing] ERROR: --dir needs a value"); return 1; } serveDir = v; break; }
                case "-f":
                case "--force": force = true; break;
                case "--auto-rename": autoRename = true; break;
                case "-q":
                case "--quiet": quiet = true; break;
                default:
                    if (key.Length > 0 && key[0] == '-')
                    {
                        Err("[Lensing] ERROR: unknown option " + key);
                        return 1;
                    }
                    if (key == "serve" && !serveMode && url.Length == 0) serveMode = true;
                    else if (url.Length == 0 && !serveMode) url = key;
                    else
                    {
                        Err("[Lensing] ERROR: unexpected argument " + key);
                        return 1;
                    }
                    break;
            }
        }

        if ((threadsMin > 0) != (threadsMax > 0) || (threadsMax > 0 && threadsMax < threadsMin))
        {
            Err("[Lensing] ERROR: --threads-min/--threads-max must both be set and max >= min");
            return 1;
        }

        if (checkUpdate || applyUpdate)
        {
            Out("当前版本: " + CoreEnv.Version);
            var info = UpdateCheck.Check(CoreEnv.Version, proxy);
            if (!info.Ok)
            {
                Err(info.Error);
                return 5;
            }
            Out("最新版本: " + info.LatestVersion + " (" + info.Tag + ")");
            if (!info.Available)
            {
                Out("已是最新版本。");
                return 0;
            }
            Out("发现新版本: " + info.ReleaseUrl);
            if (!applyUpdate) return 10;
            if (!UpdateCheck.PrepareUpdate(info, proxy, pct => Out("下载更新 " + pct + "%"), out string uerr))
            {
                Err(uerr);
                return 5;
            }
            Out("更新包已准备，程序退出后自动替换；请重新运行 lensing。");
            return 0;
        }

        if (serveMode)
            return await RunServeAsync(servePort, serveDir, apiToken, threads, limitKiB, proxy, quiet, resolverCmd);

        if (url.Length == 0)
        {
            PrintUsage();
            return 1;
        }

        var urls = UrlPattern.Expand(url);
        if (urls.Count > 0)
        {
            if (output.Length > 0)
            {
                Err("[Lensing] ERROR: --output cannot be combined with a wildcard URL");
                return 1;
            }
        }
        else urls = new List<string> { url };
        foreach (var u in urls)
        {
            if (!HasDownloadScheme(u))
            {
                Err("[Lensing] ERROR: URL must start with http(s):// or ftp(s)://");
                return 1;
            }
        }
        if (output.Length > 0)
        {
            string outDir = Path.GetDirectoryName(output) ?? "";
            if (outDir.Length > 0 && !Directory.Exists(outDir))
            {
                Err("[Lensing] ERROR: output directory does not exist: " + outDir);
                return 1;
            }
        }

        string cwd = Directory.GetCurrentDirectory();
        DownloadOptions MakeOptions(string u, string outPath) => new()
        {
            Url = u,
            OutputPath = outPath,
            Dir = cwd,
            Threads = threads,
            ChunkKiB = chunkKiB,
            Retries = retries,
            LimitBytesPerSec = (long)limitKiB * 1024L,
            Http2PoolSize = http2Pool,
            Http2StreamWindowKiB = http2WindowKiB,
            Proxy = proxy,
            Force = force,
            Headers = new List<string>(headers),
            Cookie = cookieVal,
            Mirrors = new List<string>(mirrors),
            AuthUser = authUser,
            AuthPass = authPass,
            ThreadsMin = threadsMin,
            ThreadsMax = threadsMax,
            AutoFinalizeMedia = finalizeMp4,
            AutoRename = autoRename,
            EnforceExistsConflict = true,
            ResumeOutput = true,
            OnEvent = m => LN(m)
        };

        if (proxy.Length > 0) CoreEnv.Config.Proxy = proxy;
        if (resolveShare)
        {
            string cmd = resolverCmd.Length > 0 ? resolverCmd : Resolver.Command();
            var rr = await Resolver.RunAsync(url, cookieVal, sharePassword, cmd, CancellationToken.None, true);
            if (rr.Error.Length > 0)
            {
                Err("[Lensing] ERROR: " + rr.Error);
                return 1;
            }
            if (!rr.Handled)
            {
                Err("[Lensing] ERROR: 解析器未处理该链接（UNHANDLED）");
                return 2;
            }
            if (rr.Note.Length > 0) LN("Note: " + rr.Note);
            LN("Resolver: " + rr.Files.Count + " file(s)");
            for (int i = 0; i < rr.Files.Count; i++)
            {
                var f = rr.Files[i];
                string name = f.FileName.Length > 0 ? f.FileName : f.Url;
                string line = "[Lensing]   " + (i + 1) + ". " + name;
                if (f.Size > 0) line += " (" + Fmt.Bytes(f.Size) + ")";
                Out(line);
            }
            if (resolveOnly) return 0;
            if (rr.Files.Count > 1 && output.Length > 0)
            {
                Err("[Lensing] ERROR: -o/--output 只适用于单文件解析结果");
                return 1;
            }
            if (expectSha.Length > 0 && rr.Files.Count != 1)
            {
                Err("[Lensing] ERROR: --expect-sha256 only applies to a single file result (got " + rr.Files.Count + " files)");
                return 1;
            }
            int failures = 0, lastRc = 5;
            string lastSha = "";
            foreach (var f in rr.Files)
            {
                string outPath = output.Length > 0 ? output
                    : (f.FileName.Length > 0 ? DownloadEngine.CleanFileName(f.FileName) : "");
                var eo = MakeOptions(f.Url, outPath);
                eo.Mirrors.Clear();
                if (f.Referer.Length > 0) eo.Referer = f.Referer;
                if (f.Cookie.Length > 0) eo.Cookie = f.Cookie;
                if (f.UserAgent.Length > 0) eo.UserAgent = f.UserAgent;
                var res = await new DownloadEngine().DownloadAsync(eo, null, CancellationToken.None);
                if (!res.Ok)
                {
                    failures++;
                    lastRc = res.ExitCode != 0 ? res.ExitCode : 5;
                    Err("[Lensing] ERROR: " + res.Error);
                    continue;
                }
                if (expectSha.Length > 0 && !string.Equals(res.Sha256, expectSha, StringComparison.OrdinalIgnoreCase))
                {
                    string actualBad = res.Sha256;
                    DeleteBadOutputAndState(res.OutputPath);
                    Err("[Lensing] ERROR: SHA-256 mismatch (expected " + expectSha + ", got " + actualBad + "); bad file deleted");
                    return 3;
                }
                LN("Saved: " + res.OutputPath);
                if (res.Note.Length > 0) LN("Note: " + res.Note);
                lastSha = res.Sha256;
                RunPostActions(postSteps, res, force);
            }
            if (failures > 0) return lastRc;
            if (expectSha.Length > 0) LN("SHA-256 verified OK");
            if (onComplete.Length > 0) RunOnComplete(onComplete);
            return 0;
        }

        if (urls.Count > 1)
        {
            if (expectSha.Length > 0)
            {
                Err("[Lensing] ERROR: --expect-sha256 only applies to a single URL (got " + urls.Count + ")");
                return 1;
            }
            LN("Batch: " + urls.Count + " URLs (wildcard)");
            int failures = 0, lastRc = 5, index = 0;
            foreach (var u in urls)
            {
                index++;
                LN("(" + index + "/" + urls.Count + ") " + u);
                var res = await new DownloadEngine().DownloadAsync(MakeOptions(u, ""), null, CancellationToken.None);
                if (!res.Ok)
                {
                    failures++;
                    lastRc = res.ExitCode != 0 ? res.ExitCode : 5;
                    Err("[Lensing] ERROR: " + res.Error);
                    continue;
                }
                LN("Saved: " + res.OutputPath + " (" + Fmt.Bytes(res.Size) + ")");
                if (res.Note.Length > 0) LN("Note: " + res.Note);
                RunPostActions(postSteps, res, force);
            }
            LN("Batch done: " + (urls.Count - failures) + "/" + urls.Count + " ok");
            if (failures > 0) return lastRc;
            if (onComplete.Length > 0) RunOnComplete(onComplete);
            return 0;
        }

        LN(CoreEnv.Version + " - segmented downloader");
        LN("URL: " + urls[0]);
        var result = await new DownloadEngine().DownloadAsync(MakeOptions(urls[0], output), null, CancellationToken.None);
        if (!result.Ok)
        {
            Err("[Lensing] ERROR: " + result.Error);
            return result.ExitCode != 0 ? result.ExitCode : 1;
        }
        if (expectSha.Length > 0 && !string.Equals(result.Sha256, expectSha, StringComparison.OrdinalIgnoreCase))
        {
            string actualBad = result.Sha256;
            DeleteBadOutputAndState(result.OutputPath);
            Err("[Lensing] ERROR: SHA-256 mismatch (expected " + expectSha + ", got " + actualBad + "); bad file deleted");
            return 3;
        }
        LN("Saved: " + result.OutputPath);
        if (result.Note.Length > 0) LN("Note: " + result.Note);
        RunPostActions(postSteps, result, force);
        LN("Size: " + result.Size + " bytes (" + Fmt.Bytes(result.Size) + ")");
        double avg = result.Seconds > 0.001 ? result.Size / result.Seconds : 0;
        LN("Time: " + result.Seconds.ToString("0.0", CultureInfo.InvariantCulture) + "s, average " + Fmt.Speed(avg));
        if (result.Sha256.Length > 0) Out("SHA-256: " + result.Sha256);
        if (expectSha.Length > 0) LN("SHA-256 verified OK");
        if (onComplete.Length > 0) RunOnComplete(onComplete);
        return 0;
    }

    private static void DeleteBadOutputAndState(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch { }
        try { string m = path + ".lensing-merge"; if (File.Exists(m)) File.Delete(m); } catch { }
        foreach (var suffix in new[] { ".lensing", ".lensing-hls", ".lensing-dash",
                                      ".video.mp4.lensing-dash", ".audio.m4a.lensing-dash", ".lensing-pair" })
        {
            try { string d = path + suffix; if (Directory.Exists(d)) Directory.Delete(d, true); } catch { }
        }
    }

    private static void RunPostActions(List<PostProcess.Step> steps, DownloadResult result, bool force)
    {
        if (!result.Ok || steps.Count == 0 || result.OutputPath.Length == 0) return;
        var (notes, warnings) = PostProcess.Run(steps, result.OutputPath, force);
        foreach (var n in notes) LN("Note: " + n);
        foreach (var w in warnings) Err("[Lensing] Warning: " + w);
    }

    private static void RunOnComplete(string spec)
    {
        try
        {
            if (spec == "shutdown")
            {
                Out("[Lensing] System will shut down in 60 seconds (run \"shutdown /a\" to cancel).");
                Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 60") { UseShellExecute = false, CreateNoWindow = true });
            }
            else if (spec == "sleep")
            {
                Out("[Lensing] Suspending the system...");
                Process.Start(new ProcessStartInfo("rundll32.exe", "powrprof.dll,SetSuspendState 0,1,0") { UseShellExecute = false, CreateNoWindow = true });
            }
            else if (spec.StartsWith("run:", StringComparison.Ordinal))
            {
                var psi = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
                psi.ArgumentList.Add("/c");
                psi.ArgumentList.Add(spec.Substring(4));
                using var p = Process.Start(psi);
                p?.WaitForExit();
            }
        }
        catch (Exception ex)
        {
            Err("[Lensing] ERROR: cannot start on-complete action: " + ex.Message);
        }
    }

    private static async Task<int> RunServeAsync(int port, string dir, string token, int threads,
        int limitKiB, string proxy, bool quiet, string resolver = "")
    {
        string dlDir = dir.Length > 0 ? Path.GetFullPath(dir) : Settings.DefaultDownloadDir();
        try { if (!Directory.Exists(dlDir)) Directory.CreateDirectory(dlDir); } catch { }
        CoreEnv.Config = new Settings
        {
            Dir = dlDir,
            Threads = Math.Clamp(threads, DownloadLimits.MinThreads, DownloadLimits.MaxThreads),
            MaxConcurrent = 64,
            LimitKiB = limitKiB,
            Proxy = proxy,
            Resolver = resolver,
            Port = port,
            ApiToken = token,
            ApiEnabled = true
        };
        var manager = new DownloadManager(persist: false);
        using var api = new ApiServer(manager);
        if (!api.Start(port, token))
        {
            Err("[Lensing] ERROR: " + (api.LastError.Length > 0 ? api.LastError : "cannot start API server on port " + port));
            return 1;
        }
        if (!quiet) LN("serve: http://127.0.0.1:" + port + " dir=" + dlDir);
        var exit = new TaskCompletionSource<bool>();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; exit.TrySetResult(true); };
        await exit.Task;
        manager.Shutdown();
        return 0;
    }
}
