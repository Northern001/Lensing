// 桌面端下载引擎与本地 API 的回归测试：dotnet run --project tests/engine -c Release
using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Lensing.App;

const int ServerPort = 18999;
const int ApiPort = 18998;

var server = new TestServer(ServerPort);
var engine = new DownloadEngine();
string root = Path.Combine(Path.GetTempPath(), "lensing-engine-tests-" + Guid.NewGuid().ToString("N"));
int failures = 0;

void Check(string name, bool ok, string info = "")
{
    Console.WriteLine((ok ? "PASS " : "FAIL ") + name + (info.Length > 0 ? "  [" + info + "]" : ""));
    if (!ok) failures++;
}

string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

// 每个用例一个独立目录
DownloadOptions Options(string path, string? dir = null)
{
    dir ??= Path.Combine(root, Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    return new DownloadOptions { Url = server.Url + path, Dir = dir, Threads = 4 };
}

// 进度满足条件时取消（相当于暂停），返回当时定下的输出路径。按进度而不是按时间触发，机器快慢都稳定
async Task<string> PauseWhenAsync(DownloadOptions options, Func<DownloadProgress, bool> reached)
{
    string output = "";
    using var cts = new CancellationTokenSource();
    var progress = new SyncProgress(p =>
    {
        if (p.OutputPath.Length > 0) output = p.OutputPath;
        if (reached(p)) cts.Cancel();
    });
    server.Slow = true;
    var result = await engine.DownloadAsync(options, progress, cts.Token);
    server.Slow = false;
    if (!result.Cancelled) throw new InvalidOperationException("测试前提不成立：下载没有停在中途");
    return output;
}

byte[] hlsExpected = server.Segments.SelectMany(x => x).ToArray();
CoreEnv.Config.Dir = Path.Combine(root, "default_dl");
CoreEnv.Config.MaxConcurrent = 4;
Directory.CreateDirectory(CoreEnv.Config.Dir);
DownloadManager? apiManager = null;

try
{
    // ---- 分段下载 ----
    {
        var r = await engine.DownloadAsync(Options("/a/f.bin"), null, default);
        Check("range download", r.Ok && r.Sha256 == Sha(server.FileA), r.Error);
    }
    {
        string n1 = DownloadEngine.CleanFileName("NUL.tar.gz");
        string n2 = DownloadEngine.CleanFileName("con.a.b");
        string n3 = DownloadEngine.CleanFileName("hello.bin");
        Check("reserved device names with extra dots",
            n1 == "_NUL.tar.gz" && n2 == "_con.a.b" && n3 == "hello.bin", $"{n1} / {n2} / {n3}");
    }
    {
        var o = Options("/empty.bin");
        o.Threads = 1;
        o.Retries = 1;
        using var cts = new CancellationTokenSource(10000);
        var r = await engine.DownloadAsync(o, null, cts.Token);
        Check("empty body stops after bounded retries",
            !r.Ok && !r.Cancelled && server.EmptyHits is > 0 and < 10, $"hits={server.EmptyHits}");
    }
    {
        var first = Options("/a/f.bin");
        server.Slow = true;
        var t1 = engine.DownloadAsync(first, null, default);
        await Task.Delay(400);
        var t2 = engine.DownloadAsync(Options("/b/f.bin", first.Dir), null, default);
        var r1 = await t1;
        var r2 = await t2;
        server.Slow = false;
        Check("same file name downloaded concurrently",
            r1.Ok && r2.Ok && r1.OutputPath != r2.OutputPath &&
            r1.Sha256 == Sha(server.FileA) && r2.Sha256 == Sha(server.FileB), r1.Error + r2.Error);
    }
    {
        var paused = Options("/signed1/f.bin");
        paused.Threads = 1;
        string output = await PauseWhenAsync(paused, p => p.Done > 300_000);
        var o = Options("/signed2/f.bin", paused.Dir);
        o.OutputPath = output;
        o.ResumeOutput = true;
        long resumedAt = -1;
        var progress = new SyncProgress(p => { if (resumedAt < 0) resumedAt = p.Done; });
        var r = await engine.DownloadAsync(o, progress, default);
        Check("refreshed URL with same ETag keeps progress",
            r.Ok && r.Sha256 == Sha(server.FileA) && resumedAt > 0 && r.OutputPath == output,
            $"resumed at {resumedAt}");
    }
    {
        var o = Options("/video.m4s");
        o.AudioUrl = server.Url + "/audio.m4s";
        o.Retries = 0;
        o.Mirrors.Add(server.Url + "/mirror.m4s");
        var r = await engine.DownloadAsync(o, null, default);
        Check("audio track never uses video mirrors", !r.Ok, r.Error);
    }
    {
        var o = Options("/video.m4s");
        o.Threads = 8;
        o.LimitBytesPerSec = 100_000;
        var clock = Stopwatch.StartNew();
        var r = await engine.DownloadAsync(o, null, default);
        Check("rate limit", r.Ok && clock.Elapsed.TotalSeconds > 3, $"{clock.Elapsed.TotalSeconds:0.0}s");
    }

    // ---- HLS ----
    {
        var o = Options("/list.m3u8");
        o.LimitBytesPerSec = 400_000;
        var clock = Stopwatch.StartNew();
        var r = await engine.DownloadAsync(o, null, default);
        Check("hls download honours rate limit",
            r.Ok && r.Sha256 == Sha(hlsExpected) && clock.Elapsed.TotalSeconds > 1.5,
            $"{clock.Elapsed.TotalSeconds:0.0}s");
    }
    {
        var r = await engine.DownloadAsync(Options("/sample.m3u8"), null, default);
        Check("hls unsupported encryption is an error", !r.Ok && !r.Cancelled, r.Error);
    }
    {
        var r = await engine.DownloadAsync(Options("/master.m3u8"), null, default);
        Check("hls picks variant by BANDWIDTH",
            r.Ok && Path.GetFileName(r.OutputPath) == "list.ts", Path.GetFileName(r.OutputPath));
    }
    {
        var r = await engine.DownloadAsync(Options("/bad.m3u8"), null, default);
        Check("hls missing segment is an error, not a cancel", !r.Ok && !r.Cancelled, r.Error);
    }
    {
        var paused = Options("/list.m3u8");
        string output = await PauseWhenAsync(paused, p => p.Fraction >= 0.5);
        server.SegmentHits = 0;
        var o = Options("/list.m3u8", paused.Dir);
        o.OutputPath = output;
        o.ResumeOutput = true;
        var r = await engine.DownloadAsync(o, null, default);
        Check("hls resume keeps finished segments",
            r.Ok && r.Sha256 == Sha(hlsExpected) && server.SegmentHits < 8 && r.OutputPath == output,
            $"refetched {server.SegmentHits}/8");
    }

    // ---- 正确性底线：中途换文件一致性、重试额度、限流降级参数与计时、压缩兜底 ----
    {
        var o = Options("/swap206/f.bin");
        o.Threads = 2; o.ChunkKiB = 512; o.Retries = 2;
        string expectedOut = Path.Combine(o.Dir, "f.bin");
        var r = await engine.DownloadAsync(o, null, default);
        Check("mid-download swap 206 new ETag rejected without merge",
            !r.Ok && r.ExitCode == 2 && !File.Exists(expectedOut), $"exit={r.ExitCode} err={r.Error}");
    }
    {
        var o = Options("/swap200/f.bin");
        o.Threads = 2; o.ChunkKiB = 1024; o.Retries = 3;
        var clock = Stopwatch.StartNew();
        var r = await engine.DownloadAsync(o, null, default);
        clock.Stop();
        Check("mid-download If-Range 200 rejected fast with exit 2",
            !r.Ok && r.ExitCode == 2 && clock.Elapsed.TotalSeconds < 8, $"exit={r.ExitCode} {clock.Elapsed.TotalSeconds:0.00}s err={r.Error}");
    }
    {
        var o = Options("/always500/f.bin");
        o.Threads = 1; o.ChunkKiB = 8192; o.Retries = 0;
        server.Always500Hits = 0;
        var r = await engine.DownloadAsync(o, null, default);
        Check("retries=0 sends exactly 1 request per part on 500", !r.Ok && server.Always500Hits == 1, $"hits={server.Always500Hits}");
    }
    {
        var o = Options("/always500/f.bin");
        o.Threads = 1; o.ChunkKiB = 8192; o.Retries = 2;
        server.Always500Hits = 0;
        var r = await engine.DownloadAsync(o, null, default);
        Check("retries=2 sends exactly 3 requests per part on 500", !r.Ok && server.Always500Hits == 3, $"hits={server.Always500Hits}");
    }
    {
        var o = Options("/trickle/f.bin");
        o.Threads = 1; o.ChunkKiB = 1024; o.Retries = 2;
        server.TrickleHits = 0;
        using var cts = new CancellationTokenSource(15000);
        var r = await engine.DownloadAsync(o, null, cts.Token);
        Check("tiny trickle progress does not reset retry budget forever",
            !r.Ok && !r.Cancelled && server.TrickleHits == 3, $"hits={server.TrickleHits} cancelled={r.Cancelled}");
    }
    {
        var busyMethod = typeof(DownloadEngine).GetMethod("IsConcurrencyRejected",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        bool Busy(Exception ex) => (bool)busyMethod.Invoke(null, new object[] { ex })!;
        var busyType = typeof(DownloadEngine).GetNestedType("RetryAfterException",
            System.Reflection.BindingFlags.NonPublic)!;
        var http503 = (Exception)Activator.CreateInstance(busyType, new object?[] { "HTTP 503", null })!;
        Check("IsConcurrencyRejected ignores DNS failure and connection refused",
            !Busy(new HttpRequestException("dns failed", new SocketException((int)SocketError.HostNotFound))) &&
            !Busy(new HttpRequestException("An error occurred while sending the request.",
                new SocketException((int)SocketError.HostNotFound))) &&
            !Busy(new HttpRequestException("refused", new SocketException((int)SocketError.ConnectionRefused))));
        Check("IsConcurrencyRejected still matches 503 and premature close",
            Busy(http503) && Busy(new IOException("连接提前结束")) &&
            Busy(new HttpRequestException("An error occurred while sending the request.",
                new IOException("The response ended prematurely. (ResponseEnded)"))));
    }
    {
        var o = Options("/busy/f.bin");
        o.Threads = 4; o.ChunkKiB = 64; o.Retries = 1;
        string expectedHash = Convert.ToHexString(
            SHA256.HashData(server.FileA.AsSpan(0, TestServer.BusySize))).ToLowerInvariant();
        var clock = Stopwatch.StartNew();
        var r = await engine.DownloadAsync(o, null, default);
        clock.Stop();
        Check("busy fallback halves to 2 and keeps caller options",
            r.Ok && r.Sha256 == expectedHash && r.Note.Contains("retrying with 2 connections") &&
            o.Threads == 4 && o.ThreadsMin == 0 && o.ThreadsMax == 0,
            $"ok={r.Ok} threads={o.Threads} note={r.Note} err={r.Error}");
        Check("busy fallback reports cumulative Seconds",
            r.Seconds >= clock.Elapsed.TotalSeconds - 0.6,
            $"Seconds={r.Seconds:0.00} wall={clock.Elapsed.TotalSeconds:0.00}");
    }
    {
        string zdir = Path.Combine(root, "zip_single");
        Directory.CreateDirectory(zdir);
        string input = Path.Combine(zdir, "only_me.bin");
        File.WriteAllBytes(input, Encoding.UTF8.GetBytes("payload-content-123"));
        File.WriteAllText(Path.Combine(zdir, "decoy.txt"), "should-not-be-in-zip");
        PostProcess.TryParse("archive", out var step, out _);

        Environment.SetEnvironmentVariable("LENSING_NO_TAR", "1");
        try { PostProcess.Run(new List<PostProcess.Step> { step }, input, true); }
        finally { Environment.SetEnvironmentVariable("LENSING_NO_TAR", null); }

        string zipPath = input + ".zip";
        string[] names = Array.Empty<string>();
        bool contentOk = false;
        if (File.Exists(zipPath))
        {
            using var za = System.IO.Compression.ZipFile.OpenRead(zipPath);
            names = za.Entries.Select(e => e.FullName).ToArray();
            if (za.Entries.Count == 1)
            {
                using var sr = new StreamReader(za.Entries[0].Open(), Encoding.UTF8);
                contentOk = sr.ReadToEnd() == "payload-content-123";
            }
        }
        Check("zip fallback packs only the input file, not its folder",
            names.Length == 1 && names[0] == "only_me.bin" && contentOk, string.Join(",", names));

        PostProcess.Run(new List<PostProcess.Step> { step }, input, true);
        string[] namesTar = Array.Empty<string>();
        using (var za = System.IO.Compression.ZipFile.OpenRead(zipPath))
            namesTar = za.Entries.Select(e => e.FullName).ToArray();
        Check("zip default path packs only the input file", namesTar.Length == 1 && namesTar[0] == "only_me.bin",
            string.Join(",", namesTar));
    }

    // ---- 真实 DownloadManager：cloudfile 403 重取直链、ClearFinished 云盘副本清理 ----
    // ---- 提速包：空闲工作窃取、单连接不自拆、自研慢连接看门狗 ----
    {
        string? oldWd = Environment.GetEnvironmentVariable("LENSING_SLOW_WATCHDOG");
        string? oldSplit = Environment.GetEnvironmentVariable("LENSING_NO_DYNAMIC_SPLIT");
        Environment.SetEnvironmentVariable("LENSING_SLOW_WATCHDOG", "0");
        Environment.SetEnvironmentVariable("LENSING_NO_DYNAMIC_SPLIT", "0");
        try
        {
            var o = Options("/steal/f.bin");
            o.Threads = 4; o.ChunkKiB = 1024; o.Retries = 3;
            var clock = Stopwatch.StartNew();
            using var cts = new CancellationTokenSource(30000);
            var r = await engine.DownloadAsync(o, null, cts.Token);
            clock.Stop();
            bool hashOk = r.Ok && !r.Cancelled && r.Sha256 == Sha(server.StealData) &&
                          File.Exists(r.OutputPath) && new FileInfo(r.OutputPath).Length == server.StealData.Length;
            Check("work steal keeps merged file byte-exact", hashOk,
                $"ok={r.Ok} cancelled={r.Cancelled} err={r.Error}");
            bool stealNote = o.Notes.Any(n => n.Contains("Work steal:"));
            Check("idle workers steal tail of straggler part and cut tail time",
                hashOk && stealNote && clock.Elapsed.TotalSeconds < 11.0,
                $"elapsed={clock.Elapsed.TotalSeconds:0.00}s stealNote={stealNote}");
        }
        finally
        {
            Environment.SetEnvironmentVariable("LENSING_SLOW_WATCHDOG", oldWd);
            Environment.SetEnvironmentVariable("LENSING_NO_DYNAMIC_SPLIT", oldSplit);
        }
    }
    {
        string? oldSplit = Environment.GetEnvironmentVariable("LENSING_NO_DYNAMIC_SPLIT");
        Environment.SetEnvironmentVariable("LENSING_NO_DYNAMIC_SPLIT", "0");
        try
        {
            var o = Options("/large/f.bin");
            o.Threads = 1; o.ChunkKiB = 0; o.Retries = 2;
            var r = await engine.DownloadAsync(o, null, default);
            Check("single connection (-t 1) never self-splits into smaller chunks",
                r.Ok && r.Sha256 == Sha(server.StealData) &&
                !o.Notes.Any(n => n.Contains("Dynamic split")) &&
                !o.Notes.Any(n => n.Contains("Work steal")),
                $"ok={r.Ok} notes={string.Join("|", o.Notes)}");
        }
        finally { Environment.SetEnvironmentVariable("LENSING_NO_DYNAMIC_SPLIT", oldSplit); }
    }
    {
        var envNames = new[] { "LENSING_SLOW_WATCHDOG", "LENSING_NO_DYNAMIC_SPLIT", "LENSING_WD_INTERVAL_SEC",
            "LENSING_WD_MIN_AGE_SEC", "LENSING_WD_ENDGAME_AGE_SEC", "LENSING_WD_COOLDOWN_SEC",
            "LENSING_WD_MIN_REMAIN_KIB", "LENSING_WD_MIN_KIB_S" };
        var savedEnv = envNames.ToDictionary(n => n, n => Environment.GetEnvironmentVariable(n));
        try
        {
            Environment.SetEnvironmentVariable("LENSING_SLOW_WATCHDOG", "1");
            Environment.SetEnvironmentVariable("LENSING_NO_DYNAMIC_SPLIT", "1");
            Environment.SetEnvironmentVariable("LENSING_WD_INTERVAL_SEC", "0.5");
            Environment.SetEnvironmentVariable("LENSING_WD_MIN_AGE_SEC", "2");
            Environment.SetEnvironmentVariable("LENSING_WD_ENDGAME_AGE_SEC", "2");
            Environment.SetEnvironmentVariable("LENSING_WD_COOLDOWN_SEC", "2");
            Environment.SetEnvironmentVariable("LENSING_WD_MIN_REMAIN_KIB", "64");
            Environment.SetEnvironmentVariable("LENSING_WD_MIN_KIB_S", "32");

            server.WdRequests = 0;
            server.WdFirstStreamBytes = 0;
            var o = Options("/wd_slow/f.bin");
            o.Threads = 1; o.ChunkKiB = 4096; o.Retries = 3;
            string expectedHash = Convert.ToHexString(SHA256.HashData(server.StealData.AsSpan(0, TestServer.WdSize))).ToLowerInvariant();
            var clock = Stopwatch.StartNew();
            using var cts = new CancellationTokenSource(20000);
            var r = await engine.DownloadAsync(o, null, cts.Token);
            clock.Stop();
            bool hashOk = r.Ok && !r.Cancelled && r.Sha256 == expectedHash;
            Check("watchdog reconnects a trickling stream and resumes byte-exact", hashOk,
                $"ok={r.Ok} cancelled={r.Cancelled} err={r.Error}");
            bool wdNote = o.Notes.Any(n => n.Contains("Slow watchdog"));
            Check("watchdog preempts slow stream quickly and requests resume from offset",
                hashOk && clock.Elapsed.TotalSeconds < 15.0 && server.WdRequests >= 2 && wdNote &&
                server.WdFirstStreamBytes < 512 * 1024,
                $"elapsed={clock.Elapsed.TotalSeconds:0.00}s requests={server.WdRequests} firstBytes={server.WdFirstStreamBytes} wdNote={wdNote}");
        }
        finally
        {
            foreach (var kv in savedEnv) Environment.SetEnvironmentVariable(kv.Key, kv.Value);
        }
    }
    {
        var envNames = new[] { "LENSING_SLOW_WATCHDOG", "LENSING_WD_INTERVAL_SEC", "LENSING_WD_MIN_AGE_SEC",
            "LENSING_WD_MIN_REMAIN_KIB", "LENSING_WD_MIN_KIB_S" };
        var savedEnv = envNames.ToDictionary(n => n, n => Environment.GetEnvironmentVariable(n));
        try
        {
            Environment.SetEnvironmentVariable("LENSING_SLOW_WATCHDOG", "1");
            Environment.SetEnvironmentVariable("LENSING_WD_INTERVAL_SEC", "0.3");
            Environment.SetEnvironmentVariable("LENSING_WD_MIN_AGE_SEC", "0.5");
            Environment.SetEnvironmentVariable("LENSING_WD_MIN_REMAIN_KIB", "16");
            Environment.SetEnvironmentVariable("LENSING_WD_MIN_KIB_S", "1024");
            var o = Options("/video.m4s");
            o.Threads = 1; o.ChunkKiB = 1024; o.LimitBytesPerSec = 256 * 1024; o.Retries = 2;
            var r = await engine.DownloadAsync(o, null, default);
            Check("slow-connection watchdog never fights user --limit rate limit",
                r.Ok && !o.Notes.Any(n => n.Contains("Slow watchdog")), $"ok={r.Ok} notes={string.Join("|", o.Notes)}");
        }
        finally
        {
            foreach (var kv in savedEnv) Environment.SetEnvironmentVariable(kv.Key, kv.Value);
        }
    }
    {
        var m = typeof(DownloadEngine).GetMethod("ShouldPreemptSlowConnection",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        double K = 1024.0, M = 1024.0 * 1024.0;
        Func<double, double, double, double, long, long, double, int, int, bool> Should =
            (cand, medianPeer, age, minAge, rem, minRem, minSpd, doneCnt, maxCnt) =>
                m == null ? false : (bool)m.Invoke(null,
                    new object[] { cand, medianPeer, age, minAge, rem, minRem, minSpd, doneCnt, maxCnt })!;

        Check("watchdog decision: preempts slow lone tail and slow-relative straggler",
            Should(16 * K, 0, 20, 15, (long)(50 * M), (long)M, 32 * K, 0, 3) &&
            Should(64 * K, 8 * M, 20, 15, (long)(50 * M), (long)M, 32 * K, 0, 3));
        Check("watchdog decision: does not preempt during overall uniform throttling",
            !Should(16 * K, 16 * K, 20, 15, (long)(50 * M), (long)M, 32 * K, 0, 3) &&
            !Should(30 * K, 40 * K, 20, 15, (long)(50 * M), (long)M, 32 * K, 0, 3));
        Check("watchdog decision: skips healthy connections, too-young age, tiny remainder",
            !Should(6 * M, 8 * M, 20, 15, (long)(50 * M), (long)M, 32 * K, 0, 3) &&
            !Should(16 * K, 0, 2, 15, (long)(50 * M), (long)M, 32 * K, 0, 3) &&
            !Should(16 * K, 0, 20, 15, (long)(512 * K), (long)M, 32 * K, 0, 3));
        Check("watchdog decision: respects per-part preempt budget",
            !Should(16 * K, 0, 20, 15, (long)(50 * M), (long)M, 32 * K, 3, 3) &&
            !Should(16 * K, 0, 20, 15, (long)(50 * M), (long)M, 32 * K, 0, 0));
    }

    {
        string? oldWd = Environment.GetEnvironmentVariable("LENSING_SLOW_WATCHDOG");
        Environment.SetEnvironmentVariable("LENSING_SLOW_WATCHDOG", "0");
        try
        {
            var o = Options("/steal/f.bin");
            o.Threads = 4; o.ChunkKiB = 1024; o.Retries = 3; o.Force = false; o.ResumeOutput = true;
            string outPath = Path.Combine(o.Dir, "orphan_out.bin");
            o.OutputPath = outPath;
            string stateDir = outPath + ".lensing";
            Directory.CreateDirectory(stateDir);
            var dto = new
            {
                Url = o.Url, FinalUrl = o.Url, ETag = "\"steal-v1\"", LastModified = "",
                Total = server.StealData.LongLength, Mode = "range",
                Parts = Enumerable.Range(0, 4).Select(i => new
                {
                    Start = i * 1048576L,
                    End = (i + 1) * 1048576L - 1,
                    File = "part-" + i.ToString("000") + ".bin"
                }).ToList()
            };
            File.WriteAllText(Path.Combine(stateDir, "state.json"),
                System.Text.Json.JsonSerializer.Serialize(dto));
            // 合法分片 0 的部分前缀（256 KiB 正确字节）
            File.WriteAllBytes(Path.Combine(stateDir, "part-000.bin"),
                server.StealData.AsSpan(0, 262144).ToArray());
            // 模拟上次崩溃遗留、state.json 中不存在的孤儿分片文件（内容是错误区间的 0xA5 字节）
            string orphanFile = Path.Combine(stateDir, "part-004.bin");
            File.WriteAllBytes(orphanFile, Enumerable.Repeat((byte)0xA5, 131072).ToArray());

            var r = await engine.DownloadAsync(o, null, default);
            bool ok = r.Ok && r.Sha256 == Sha(server.StealData) &&
                      File.Exists(outPath) && new FileInfo(outPath).Length == server.StealData.Length;
            Check("resume never adopts bytes from orphan part files on disk", ok,
                $"ok={r.Ok} err={r.Error} shaMatch={r.Sha256 == Sha(server.StealData)}");
        }
        finally
        {
            Environment.SetEnvironmentVariable("LENSING_SLOW_WATCHDOG", oldWd);
        }
    }

    // ---- 302 手动跳转凭据边界 / FinalUrl 直连与非 Range 单流重试 ----
    {
        const int destPort = 18997;
        var destServer = new TestServer(destPort, "127.0.0.1");
        string? oldTarget = server.RedirectTarget;
        try
        {
            server.RedirectTarget = destServer.Url + "/dest_redir.bin";
            server.OriginRedirectHits = 0;
            destServer.DestCookies.Clear();
            destServer.DestAuths.Clear();
            destServer.DestFileHits = 0;

            var o = Options("/redir_cross");
            o.Threads = 4; o.ChunkKiB = 512; o.Retries = 2;
            o.Cookie = "session=SECRET_COOKIE_188";
            o.AuthUser = "bob"; o.AuthPass = "pw188";
            o.Headers.Add("Authorization: Bearer SECRET_TOKEN_188");
            using var cts = new CancellationTokenSource(30000);
            var r = await engine.DownloadAsync(o, null, cts.Token);
            string bobBasic = Convert.ToBase64String(Encoding.UTF8.GetBytes("bob:pw188"));

            Check("302 cross-host download succeeds with exact hash",
                r.Ok && r.Sha256 == Sha(server.FileA), $"ok={r.Ok} err={r.Error} destHits={destServer.DestFileHits}");
            bool leakedCookie = destServer.DestCookies.Any(c => c != null && c.Contains("SECRET_COOKIE_188"));
            bool leakedAuth = destServer.DestAuths.Any(a => a != null &&
                (a.Contains(bobBasic) || a.Contains("SECRET_TOKEN_188")));
            Check("302 cross-host never leaks manual Cookie or Authorization to target host",
                destServer.DestFileHits > 0 && !leakedCookie && !leakedAuth,
                $"destHits={destServer.DestFileHits} leakedCookie={leakedCookie} leakedAuth={leakedAuth}");
            Check("parts download directly from final URL without re-hitting origin 302 per part",
                r.Ok && server.OriginRedirectHits <= 3 && destServer.DestFileHits >= 5 &&
                destServer.DestFileHits > server.OriginRedirectHits,
                $"origin302Hits={server.OriginRedirectHits} destHits={destServer.DestFileHits}");
        }
        finally
        {
            server.RedirectTarget = oldTarget;
        }
    }
    {
        server.WholeCutEvery = false;
        server.WholeGetHits = 0;
        var o = Options("/flaky_whole.bin");
        o.Threads = 1; o.Retries = 2;
        using var cts = new CancellationTokenSource(30000);
        var r = await engine.DownloadAsync(o, null, cts.Token);
        bool hashOk = r.Ok && r.Sha256 == Sha(server.FileA) &&
                      File.Exists(r.OutputPath) && new FileInfo(r.OutputPath).Length == server.FileA.Length;
        Check("non-Range whole stream retries after cut and succeeds with exact hash",
            hashOk, $"ok={r.Ok} err={r.Error} hits={server.WholeGetHits} sha={r.Sha256}");
        Check("non-Range retry count matches actual attempts (1 cut + 1 retry = 2 GETs)",
            server.WholeGetHits == 2, $"hits={server.WholeGetHits}");
    }
    {
        server.WholeCutEvery = true;
        server.WholeGetHits = 0;
        try
        {
            var o = Options("/flaky_whole.bin");
            o.Threads = 1; o.Retries = 2;
            using var cts = new CancellationTokenSource(30000);
            var r = await engine.DownloadAsync(o, null, cts.Token);
            Check("non-Range persistent failure stops after retries+1 attempts (3 GETs for --retries 2)",
                !r.Ok && !r.Cancelled && server.WholeGetHits == 3, $"ok={r.Ok} hits={server.WholeGetHits} err={r.Error}");
        }
        finally
        {
            server.WholeCutEvery = false;
        }
    }
    {
        server.WholeGetHits = 0;
        var o = Options("/whole_429.bin");
        o.Threads = 1; o.Retries = 2;
        var clock = Stopwatch.StartNew();
        var r = await engine.DownloadAsync(o, null, default);
        clock.Stop();
        Check("non-Range 429 honours Retry-After and retries to success",
            r.Ok && r.Sha256 == Sha(server.FileA) && clock.Elapsed.TotalSeconds >= 0.85 && server.WholeGetHits == 2,
            $"ok={r.Ok} elapsed={clock.Elapsed.TotalSeconds:0.00}s hits={server.WholeGetHits} err={r.Error}");
    }

    Resolver.ResetHooks();
    {
        int cloudCalls = 0;
        string seenSvc = "", seenId = "", seenCookie = "";
        Resolver.CloudDirectHook = (cmd, service, id, name, size, cookie, ct) =>
        {
            Interlocked.Increment(ref cloudCalls);
            seenSvc = service; seenId = id; seenCookie = cookie;
            var rr = new ResolveResult { Handled = true };
            rr.Files.Add(new ResolvedFile
            {
                Url = server.Url + "/cloudfile_dl/data.bin?fresh=1",
                FileName = "data.bin",
                UserAgent = "UA-test"
            });
            return Task.FromResult(rr);
        };
        string ddir = Path.Combine(root, "dm_cloud");
        Directory.CreateDirectory(ddir);
        var mgr = new DownloadManager(persist: false);
        try
        {
            var task = mgr.Add(new TaskRequest
            {
                Url = server.Url + "/cloudfile_dl/data.bin",
                Dir = ddir,
                Name = "data.bin",
                Threads = 2,
                ExplicitName = true,
                Start = true,
                ResolveUrl = "https://pan.xunlei.com/",
                ResolveCookie = "sess=fake",
                Pending = "cloudfile|xunlei|fid-42"
            });
            var deadline = DateTime.UtcNow.AddSeconds(25);
            while (DateTime.UtcNow < deadline && task.State != TaskState.Done &&
                   task.State != TaskState.Error && task.State != TaskState.Cancelled)
                await Task.Delay(100);
            string outPath = string.IsNullOrWhiteSpace(task.OutputPath)
                ? Path.Combine(ddir, "data.bin") : task.OutputPath;
            string hash = File.Exists(outPath)
                ? Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(outPath))).ToLowerInvariant() : "";
            Check("DownloadManager cloudfile 403 refresh downloads expected content",
                task.State == TaskState.Done && hash == Sha(server.FileA), $"state={task.State} msg={task.Message}");
            Check("DownloadManager cloudfile refresh calls cloud_direct with service/id/cookie",
                cloudCalls == 1 && seenSvc == "xunlei" && seenId == "fid-42" && seenCookie == "sess=fake",
                $"calls={cloudCalls} svc={seenSvc} id={seenId}");
            mgr.Shutdown();
        }
        finally
        {
            mgr.Shutdown();
        }
    }
    {
        var cleaned = new List<string>();
        Resolver.CleanupHook = (cmd, cleanup, cookie) =>
        {
            lock (cleaned) cleaned.Add(cleanup);
            return Task.FromResult(new ResolveResult { Handled = true });
        };
        var mgr = new DownloadManager(persist: false);
        try
        {
            var task = mgr.Add(new TaskRequest
            {
                Url = server.Url + "/a/f.bin",
                Dir = Path.Combine(root, "dm_clear"),
                Name = "clear_me.bin",
                Start = false,
                ResolveUrl = "https://pan.xunlei.com/",
                ResolveCookie = "sess=fake",
                Cleanup = "xunlei|folder|777"
            });
            mgr.Cancel(task);
            bool wasCancelled = task.State == TaskState.Cancelled;
            mgr.ClearFinished();
            bool removed = !mgr.Snapshot().Any(t => t.Id == task.Id);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                lock (cleaned) { if (cleaned.Contains("xunlei|folder|777")) break; }
                await Task.Delay(50);
            }
            bool cleanedCloud = false;
            lock (cleaned) cleanedCloud = cleaned.Contains("xunlei|folder|777");
            Check("ClearFinished removes Cancelled task", wasCancelled && removed);
            Check("ClearFinished schedules cloud copy cleanup for Cancelled task", cleanedCloud);
            mgr.Shutdown();
        }
        finally
        {
            mgr.Shutdown();
        }
    }
    Resolver.ResetHooks();

    // ---- 本地 API 的调用方校验 ----
    apiManager = new DownloadManager(persist: false);
    using var api = new ApiServer(apiManager);
    if (!api.Start(ApiPort, "")) throw new InvalidOperationException("API: " + api.LastError);

    async Task CheckApi(string name, bool allowed, params string[] headers)
    {
        using var client = new TcpClient("127.0.0.1", ApiPort);
        using var stream = client.GetStream();
        string request = "GET /api/download?url=http%3A%2F%2Fexample.test%2Ff HTTP/1.1\r\n" +
                         $"Host: 127.0.0.1:{ApiPort}\r\n" +
                         string.Concat(headers.Select(h => h + "\r\n")) + "\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request));
        using var reader = new StreamReader(stream);
        string status = await reader.ReadLineAsync() ?? "";
        Check("api " + name, status.Contains(allowed ? " 200 " : " 403 "), status);
    }

    await CheckApi("allows local tools", true);
    await CheckApi("allows extension", true,
        "Origin: chrome-extension://nccabneokjklhpbchcnmfofhhngipjhp",
        "Sec-Fetch-Site: cross-site", "Sec-Fetch-Mode: cors");
    await CheckApi("allows extension without Origin", true, "Sec-Fetch-Site: none", "Sec-Fetch-Mode: cors");
    await CheckApi("allows localhost page", true, "Origin: http://localhost:3000");
    await CheckApi("allows address bar", true, "Sec-Fetch-Site: none", "Sec-Fetch-Mode: navigate");
    await CheckApi("rejects web page", false, "Origin: http://evil.test");
    await CheckApi("rejects localhost prefix", false, "Origin: http://localhost.evil.test");
    await CheckApi("rejects 127.0.0.1 prefix", false, "Origin: http://127.0.0.1.evil.test");
    await CheckApi("rejects <img> with Referer", false, "Referer: http://evil.test/");
    await CheckApi("rejects <img> without Referer", false,
        "Sec-Fetch-Site: cross-site", "Sec-Fetch-Mode: no-cors");
}
finally
{
    try { apiManager?.Shutdown(); } catch { }
    try { Directory.Delete(root, true); } catch { }
}

Console.WriteLine(failures == 0 ? "all passed" : failures + " failed");
return failures == 0 ? 0 : 1;

internal sealed class SyncProgress : IProgress<DownloadProgress>
{
    private readonly Action<DownloadProgress> _sink;
    public SyncProgress(Action<DownloadProgress> sink) => _sink = sink;
    public void Report(DownloadProgress value) => _sink(value);
}
