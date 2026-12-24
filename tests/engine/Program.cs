// 桌面端下载引擎与本地 API 的回归测试：dotnet run --project tests/engine -c Release
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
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
    // ---- 1.8.9 DASH 修复包与 HLS 连带修复 ----
    {
        byte[] Mk(int size, int seed)
        {
            var b = new byte[size];
            new Random(seed).NextBytes(b);
            return b;
        }
        byte[] Cat(params byte[][] parts)
        {
            using var ms = new MemoryStream();
            foreach (var p in parts) ms.Write(p, 0, p.Length);
            return ms.ToArray();
        }
        byte[] Cut(byte[] src, int a, int b) => src[a..b];
        void Put(string path, string xml) => server.Files[path] = Encoding.UTF8.GetBytes(xml);
        string MediaMpd(string tplAttrs, string inner, string dur = "PT4S") =>
            "<MPD type=\"static\" mediaPresentationDuration=\"" + dur + "\"><Period duration=\"" + dur + "\">" +
            "<AdaptationSet contentType=\"video\" mimeType=\"video/mp4\"><Representation id=\"v\" bandwidth=\"1000000\">" +
            "<SegmentTemplate " + tplAttrs + ">" + inner + "</SegmentTemplate></Representation></AdaptationSet></Period></MPD>";

        // 1) SegmentTimeline r="-1" 到 Period 末尾
        {
            byte[] i0 = Mk(2048, 1001);
            byte[][] ss = { Mk(32768, 1010), Mk(32768, 1011), Mk(32768, 1012), Mk(32768, 1013) };
            server.Files["/d189/r11-init.mp4"] = i0;
            int[] ts = { 0, 2000, 4000, 6000 };
            for (int k = 0; k < 4; k++) server.Files[$"/d189/r11-{ts[k]}.m4s"] = ss[k];
            Put("/d189/r11.mpd", MediaMpd("initialization=\"r11-init.mp4\" media=\"r11-$Time$.m4s\" timescale=\"1000\"",
                "<SegmentTimeline><S t=\"0\" d=\"2000\" r=\"-1\"/></SegmentTimeline>", "PT8S"));
            byte[] expected = Cat(i0, ss[0], ss[1], ss[2], ss[3]);
            var r = await engine.DownloadAsync(Options("/d189/r11.mpd"), null, default);
            Check("DASH SegmentTimeline r=-1 expands to period end",
                r.Ok && r.Sha256 == Sha(expected) && server.HitsOf("/d189/r11-6000.m4s") == 1,
                $"size={r.Size} hits6000={server.HitsOf("/d189/r11-6000.m4s")} err={r.Error}");
        }
        // 2) SegmentTimeline r="-1" 遇到下一个显式 S@t 停止
        {
            byte[] i0 = Mk(1024, 1101);
            ulong[] ts = { 0, 2000, 4000, 6000, 9000 };
            var blobs = new List<byte[]> { i0 };
            server.Files["/d189/r11b-init.mp4"] = i0;
            for (int k = 0; k < ts.Length; k++)
            {
                byte[] b = Mk(16384, 1110 + k);
                blobs.Add(b);
                server.Files[$"/d189/r11b-{ts[k]}.m4s"] = b;
            }
            Put("/d189/r11b.mpd", MediaMpd("initialization=\"r11b-init.mp4\" media=\"r11b-$Time$.m4s\" timescale=\"1000\"",
                "<SegmentTimeline><S t=\"0\" d=\"2000\" r=\"-1\"/><S t=\"6000\" d=\"3000\" r=\"1\"/></SegmentTimeline>", "PT30S"));
            byte[] expected = Cat(blobs.ToArray());
            var r = await engine.DownloadAsync(Options("/d189/r11b.mpd"), null, default);
            int totalSegHits = ts.Sum(t => server.HitsOf($"/d189/r11b-{t}.m4s"));
            Check("DASH SegmentTimeline r=-1 stops at next explicit S@t",
                r.Ok && r.Sha256 == Sha(expected) && totalSegHits == 5,
                $"size={r.Size} segHits={totalSegHits} err={r.Error}");
        }
        // 3) duration 模式 $Time$ + presentationTimeOffset
        {
            byte[] i0 = Mk(1024, 1201);
            byte[] s1 = Mk(32768, 1202), s2 = Mk(32768, 1203), s3 = Mk(32768, 1204);
            server.Files["/d189/dto-init.mp4"] = i0;
            server.Files["/d189/dto-2000.m4s"] = s1;
            server.Files["/d189/dto-4000.m4s"] = s2;
            server.Files["/d189/dto-6000.m4s"] = s3;
            string xml = "<MPD type=\"static\" mediaPresentationDuration=\"PT6S\"><Period>" +
                "<AdaptationSet contentType=\"video\" mimeType=\"video/mp4\">" +
                "<SegmentTemplate initialization=\"dto-init.mp4\" media=\"dto-$Time$.m4s\" timescale=\"1000\" duration=\"2000\" startNumber=\"4\" presentationTimeOffset=\"2000\"/>" +
                "<Representation id=\"v\" bandwidth=\"1000000\"/></AdaptationSet></Period></MPD>";
            Put("/d189/dto.mpd", xml);
            byte[] expected = Cat(i0, s1, s2, s3);
            var r = await engine.DownloadAsync(Options("/d189/dto.mpd"), null, default);
            bool literalDollar = server.PathHits.Keys.Any(k => k.Contains('$'));
            Check("DASH duration mode fills $Time$ with presentationTimeOffset",
                r.Ok && r.Sha256 == Sha(expected) && !literalDollar &&
                server.HitsOf("/d189/dto-2000.m4s") == 1 && server.HitsOf("/d189/dto-6000.m4s") == 1,
                $"size={r.Size} literalTpl={literalDollar} err={r.Error}");
        }
        // 4) SegmentList Initialization@range + 单字节 mediaRange N-N
        {
            byte[] pack = Mk(32768, 2001);
            server.Files["/d189/slr_pack.bin"] = pack;
            Put("/d189/slr.mpd", "<MPD type=\"static\"><Period><AdaptationSet contentType=\"video\" mimeType=\"video/mp4\">" +
                "<Representation id=\"v\" bandwidth=\"800000\"><SegmentList>" +
                "<Initialization sourceURL=\"slr_pack.bin\" range=\"0-4095\"/>" +
                "<SegmentURL media=\"slr_pack.bin\" mediaRange=\"4097-32767\"/>" +
                "<SegmentURL media=\"slr_pack.bin\" mediaRange=\"4096-4096\"/>" +
                "</SegmentList></Representation></AdaptationSet></Period></MPD>");
            byte[] expected = Cat(Cut(pack, 0, 4096), Cut(pack, 4097, 32768), Cut(pack, 4096, 4097));
            var r = await engine.DownloadAsync(Options("/d189/slr.mpd"), null, default);
            bool singleRangeSent = server.RecordedRanges.Any(x => x == "/d189/slr_pack.bin bytes=4096-4096");
            bool noFullGet = !server.FullGetPaths.Contains("/d189/slr_pack.bin");
            Check("DASH SegmentList init range and single-byte mediaRange N-N",
                r.Ok && r.Sha256 == Sha(expected) && singleRangeSent && noFullGet,
                $"size={r.Size} singleRange={singleRangeSent} noFullGet={noFullGet} err={r.Error}");
        }
        // 5) 非法 mediaRange 直接报错，不静默拉全文件
        {
            byte[] pack = Mk(16384, 2101);
            server.Files["/d189/badsl_pack.bin"] = pack;
            Put("/d189/badsl.mpd", "<MPD type=\"static\"><Period><AdaptationSet contentType=\"video\" mimeType=\"video/mp4\">" +
                "<Representation id=\"v\" bandwidth=\"800000\"><SegmentList>" +
                "<SegmentURL media=\"badsl_pack.bin\" mediaRange=\"500-100\"/>" +
                "</SegmentList></Representation></AdaptationSet></Period></MPD>");
            var r = await engine.DownloadAsync(Options("/d189/badsl.mpd"), null, default);
            Check("DASH malformed mediaRange fails without full-file GET",
                !r.Ok && server.HitsOf("/d189/badsl_pack.bin") == 0 && !server.FullGetPaths.Contains("/d189/badsl_pack.bin"),
                $"ok={r.Ok} hits={server.HitsOf("/d189/badsl_pack.bin")}");
        }
        // 6) SegmentBase on-demand：indexRange 拉取 sidx 解析字节区间 + Initialization@range
        {
            byte[] init = Mk(4096, 2201), sA = Mk(50000, 2202), sB = Mk(60000, 2203), sC = Mk(40000, 2204);
            int[] lens = { sA.Length, sB.Length, sC.Length };
            byte[] sidx;
            {
                int boxSize = 32 + 12 * lens.Length;
                using var ms = new MemoryStream();
                void U16(int v) { ms.WriteByte((byte)((v >> 8) & 0xFF)); ms.WriteByte((byte)(v & 0xFF)); }
                void U32(uint v) { for (int sh = 24; sh >= 0; sh -= 8) ms.WriteByte((byte)((v >> sh) & 0xFF)); }
                U32((uint)boxSize); ms.Write(Encoding.ASCII.GetBytes("sidx"));
                ms.WriteByte(0); ms.WriteByte(0); ms.WriteByte(0); ms.WriteByte(0);
                U32(1); U32(1000); U32(0); U32(0);
                U16(0); U16(lens.Length);
                foreach (int len in lens) { U32((uint)len); U32(2000); U32(0x10000000); }
                sidx = ms.ToArray();
            }
            int sidxStart = init.Length, sidxEnd = sidxStart + sidx.Length - 1;
            byte[] wholeFile = Cat(init, sidx, sA, sB, sC);
            server.Files["/d189/od.mp4"] = wholeFile;
            Put("/d189/od.mpd", "<MPD type=\"static\" mediaPresentationDuration=\"PT6S\"><Period><AdaptationSet contentType=\"video\" mimeType=\"video/mp4\">" +
                "<Representation id=\"v\" bandwidth=\"1500000\"><BaseURL>od.mp4</BaseURL>" +
                $"<SegmentBase indexRange=\"{sidxStart}-{sidxEnd}\"><Initialization range=\"0-{sidxStart - 1}\"/></SegmentBase>" +
                "</Representation></AdaptationSet></Period></MPD>");
            byte[] expected = Cat(init, sA, sB, sC);
            var r = await engine.DownloadAsync(Options("/d189/od.mpd"), null, default);
            bool sidxRangeAsked = server.RecordedRanges.Any(x => x == $"/d189/od.mp4 bytes={sidxStart}-{sidxEnd}");
            Check("DASH SegmentBase parses sidx ranges without downloading whole file",
                r.Ok && r.Sha256 == Sha(expected) && r.Size == expected.Length && sidxRangeAsked &&
                !server.FullGetPaths.Contains("/d189/od.mp4"),
                $"size={r.Size} expSize={expected.Length} sidxRange={sidxRangeAsked} err={r.Error}");
        }
        // 7) DASH 进度：下载中 Fraction / Speed / OutputPath 都有实时值
        {
            byte[] i0 = Mk(2048, 2301);
            server.Files["/d189/prog-init.mp4"] = i0;
            var segBlobs = new List<byte[]> { i0 };
            for (int k = 1; k <= 4; k++)
            {
                string p = $"/d189/prog-{k}.m4s";
                byte[] b = Mk(128 * 1024, 2310 + k);
                server.Files[p] = b;
                server.Rules[p] = new TestServer.FaultRule { DelayMsPerChunk = 100, ChunkBytes = 16384 };
                segBlobs.Add(b);
            }
            Put("/d189/prog.mpd", MediaMpd("initialization=\"prog-init.mp4\" media=\"prog-$Number$.m4s\" timescale=\"1000\"",
                "<SegmentTimeline><S t=\"0\" d=\"1000\" r=\"3\"/></SegmentTimeline>", "PT4S"));
            byte[] expected = Cat(segBlobs.ToArray());
            var ticks = new List<DownloadProgress>();
            var gate = new object();
            var prog = new SyncProgress(p => { lock (gate) ticks.Add(p); });
            var o = Options("/d189/prog.mpd");
            o.Threads = 1;
            var r = await engine.DownloadAsync(o, prog, default);
            List<DownloadProgress> snap;
            lock (gate) snap = ticks.ToList();
            int fracTicks = snap.Count(t => t.Fraction.HasValue && t.Fraction.Value > 0 && t.Fraction.Value < 1.0);
            int speedTicks = snap.Count(t => t.Speed > 0 && t.Done > 0 && t.Done < r.Size);
            bool outInProgress = snap.Any(t => t.OutputPath.Length > 0 && t.Fraction.HasValue && t.Fraction.Value > 0);
            Check("DASH reports live Fraction, Speed and OutputPath before completion",
                r.Ok && r.Sha256 == Sha(expected) && fracTicks >= 2 && speedTicks >= 2 && outInProgress,
                $"fracTicks={fracTicks} speedTicks={speedTicks} outPath={outInProgress} totalTicks={snap.Count} err={r.Error}");
        }
        // 8) DASH 404 快失败不重试
        {
            byte[] i0 = Mk(1024, 2401), s2 = Mk(32768, 2402);
            server.Files["/d189/d404-init.mp4"] = i0;
            server.Files["/d189/d404-2.m4s"] = s2;
            server.Rules["/d189/d404-1.m4s"] = new TestServer.FaultRule { FailFirst = int.MaxValue, Status = 404 };
            Put("/d189/d404.mpd", "<MPD type=\"static\" mediaPresentationDuration=\"PT2S\"><Period duration=\"PT2S\">" +
                "<AdaptationSet contentType=\"video\" mimeType=\"video/mp4\">" +
                "<SegmentTemplate initialization=\"d404-init.mp4\" media=\"d404-$Number$.m4s\" duration=\"1000\" timescale=\"1000\"/>" +
                "<Representation id=\"v\" bandwidth=\"1000000\"/></AdaptationSet></Period></MPD>");
            var o = Options("/d189/d404.mpd");
            o.Retries = 3; o.Threads = 2;
            var sw = Stopwatch.StartNew();
            var r = await engine.DownloadAsync(o, null, default);
            sw.Stop();
            Check("DASH 404 segment fails fast without retries",
                !r.Ok && !r.Cancelled && server.HitsOf("/d189/d404-1.m4s") == 1,
                $"hits={server.HitsOf("/d189/d404-1.m4s")} sec={sw.Elapsed.TotalSeconds:0.0} exit={r.ExitCode} err={r.Error}");
        }
        // 9) DASH 429 遵守 Retry-After
        {
            byte[] s1 = Mk(32768, 2501);
            server.Files["/d189/d429-1.m4s"] = s1;
            server.Rules["/d189/d429-1.m4s"] = new TestServer.FaultRule { FailFirst = 1, Status = 429, RetryAfterSec = 1 };
            Put("/d189/d429.mpd", MediaMpd("media=\"d429-$Number$.m4s\" duration=\"1000\" timescale=\"1000\"", "", "PT1S"));
            var o = Options("/d189/d429.mpd");
            o.Retries = 2; o.Threads = 1;
            var sw = Stopwatch.StartNew();
            var r = await engine.DownloadAsync(o, null, default);
            sw.Stop();
            Check("DASH 429 honours Retry-After before retrying",
                r.Ok && r.Sha256 == Sha(s1) && server.HitsOf("/d189/d429-1.m4s") == 2 && sw.Elapsed.TotalSeconds >= 0.9,
                $"hits={server.HitsOf("/d189/d429-1.m4s")} sec={sw.Elapsed.TotalSeconds:0.00} err={r.Error}");
        }
        // 10) DASH 某分片重试耗尽先留到最后集中补拉，不立刻取消其它健康分片
        {
            var blobs = new List<byte[]>();
            for (int k = 1; k <= 4; k++)
            {
                byte[] b = Mk(32768, 2600 + k);
                blobs.Add(b);
                server.Files[$"/d189/df-{k}.m4s"] = b;
            }
            server.Rules["/d189/df-2.m4s"] = new TestServer.FaultRule { FailFirst = 2, Status = 500 };
            Put("/d189/df.mpd", MediaMpd("media=\"df-$Number$.m4s\" duration=\"1000\" timescale=\"1000\"", "", "PT4S"));
            server.RequestLog.Clear();
            var o = Options("/d189/df.mpd");
            o.Retries = 2; o.Threads = 1;
            var r = await engine.DownloadAsync(o, null, default);
            var m4sOrder = server.RequestLog.Where(p => p.EndsWith(".m4s", StringComparison.Ordinal)).ToList();
            bool interleaved = m4sOrder.Count == 6 && m4sOrder[0] == "/d189/df-1.m4s" &&
                               m4sOrder[1] == "/d189/df-2.m4s" && m4sOrder[2] == "/d189/df-3.m4s" &&
                               m4sOrder[3] == "/d189/df-4.m4s" && m4sOrder[4] == "/d189/df-2.m4s" && m4sOrder[5] == "/d189/df-2.m4s";
            Check("DASH transient segment failure deferred to queue tail within retry budget",
                r.Ok && r.Sha256 == Sha(Cat(blobs.ToArray())) && server.HitsOf("/d189/df-2.m4s") == 3 && interleaved &&
                o.Notes.Any(n => n.Contains("retry pass", StringComparison.OrdinalIgnoreCase)),
                $"hits={server.HitsOf("/d189/df-2.m4s")} err={r.Error} notes={string.Join("|", o.Notes)}");
        }
        // 11) DASH sidecar 指纹忽略签名 query（链接刷新仍可续传）
        {
            byte[] i0 = Mk(1024, 2701), s1 = Mk(16384, 2702), s2 = Mk(16384, 2703);
            server.Files["/d189/fp-init.mp4"] = i0;
            server.Files["/d189/fp/fp-1.m4s"] = s1;
            server.Files["/d189/fp/fp-2.m4s"] = s2;
            Put("/d189/fp/test.mpd", MediaMpd("initialization=\"../fp-init.mp4\" media=\"fp-$Number$.m4s\" duration=\"1000\" timescale=\"1000\"", "", "PT2S"));
            string outPath = Path.Combine(root, "fp_" + Guid.NewGuid().ToString("N"), "test.mp4");
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            server.Rules["/d189/fp/fp-2.m4s"] = new TestServer.FaultRule { FailFirst = int.MaxValue, Status = 500 };
            var o1 = Options("/d189/fp/test.mpd?tok=AAA");
            o1.OutputPath = outPath; o1.Threads = 1; o1.Retries = 0; o1.ResumeOutput = true;
            var r1 = await engine.DownloadAsync(o1, null, default);
            bool cacheFileKept = File.Exists(Path.Combine(outPath + ".lensing-dash", "seg_00000.bin"));
            server.Rules.TryRemove("/d189/fp/fp-2.m4s", out _);
            int seg0Before = server.HitsOf("/d189/fp/fp-1.m4s");
            var o2 = Options("/d189/fp/test.mpd?tok=BBB");
            o2.OutputPath = outPath; o2.Threads = 1; o2.Retries = 0; o2.ResumeOutput = true;
            var r2 = await engine.DownloadAsync(o2, null, default);
            Check("DASH sidecar fingerprint ignores URL token query changes",
                !r1.Ok && cacheFileKept && r2.Ok && r2.Sha256 == Sha(Cat(i0, s1, s2)) && server.HitsOf("/d189/fp/fp-1.m4s") == seg0Before,
                $"r1ok={r1.Ok} kept={cacheFileKept} r2ok={r2.Ok} seg0hits={server.HitsOf("/d189/fp/fp-1.m4s")}(before {seg0Before})");
        }
        // 12) DASH 续传时校验已存在 seg 文件预期长度（截断缓存不信）
        {
            byte[] s1 = Mk(32768, 2801), s2 = Mk(32768, 2802);
            server.Files["/d189/tc-1.m4s"] = s1;
            server.Files["/d189/tc-2.m4s"] = s2;
            Put("/d189/tc.mpd", MediaMpd("media=\"tc-$Number$.m4s\" duration=\"1000\" timescale=\"1000\"", "", "PT2S"));
            string outPath = Path.Combine(root, "tc_" + Guid.NewGuid().ToString("N"), "tc.mp4");
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            server.Rules["/d189/tc-2.m4s"] = new TestServer.FaultRule { FailFirst = int.MaxValue, Status = 500 };
            var o1 = Options("/d189/tc.mpd");
            o1.OutputPath = outPath; o1.Threads = 1; o1.Retries = 0; o1.ResumeOutput = true;
            var r1 = await engine.DownloadAsync(o1, null, default);
            string seg0File = Path.Combine(outPath + ".lensing-dash", "seg_00000.bin");
            bool truncated = File.Exists(seg0File);
            if (truncated) File.WriteAllBytes(seg0File, new byte[10]);
            server.Rules.TryRemove("/d189/tc-2.m4s", out _);
            var o2 = Options("/d189/tc.mpd");
            o2.OutputPath = outPath; o2.Threads = 1; o2.Retries = 0; o2.ResumeOutput = true;
            var r2 = await engine.DownloadAsync(o2, null, default);
            Check("DASH resume re-downloads cached segment with wrong length",
                !r1.Ok && truncated && r2.Ok && r2.Sha256 == Sha(Cat(s1, s2)),
                $"r1ok={r1.Ok} trunc={truncated} r2ok={r2.Ok} hashMatch={r2.Sha256 == Sha(Cat(s1, s2))}");
        }
        // 13) DASH sidecar 指纹包含分段 Range（mediaRange 变了不复用旧 seg）
        {
            byte[] pA = Mk(8192, 2901), pB = Mk(2048, 2902), pC = Mk(2048, 2903);
            server.Files["/d189/rfA.bin"] = pA;
            server.Files["/d189/rfB.bin"] = pB;
            server.Files["/d189/rfC.bin"] = pC;
            string MpdRf(string r0) => "<MPD type=\"static\"><Period><AdaptationSet contentType=\"video\" mimeType=\"video/mp4\">" +
                "<Representation id=\"v\" bandwidth=\"800000\"><SegmentList>" +
                $"<SegmentURL media=\"rfA.bin\" mediaRange=\"{r0}\"/>" +
                "<SegmentURL media=\"rfB.bin\" mediaRange=\"0-1023\"/>" +
                "<SegmentURL media=\"rfC.bin\" mediaRange=\"0-1023\"/>" +
                "</SegmentList></Representation></AdaptationSet></Period></MPD>";
            Put("/d189/rf.mpd", MpdRf("0-2047"));
            string outPath = Path.Combine(root, "rf_" + Guid.NewGuid().ToString("N"), "rf.mp4");
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            server.Rules["/d189/rfC.bin"] = new TestServer.FaultRule { FailFirst = int.MaxValue, Status = 500 };
            var o1 = Options("/d189/rf.mpd");
            o1.OutputPath = outPath; o1.Threads = 1; o1.Retries = 0; o1.ResumeOutput = true;
            var r1 = await engine.DownloadAsync(o1, null, default);
            Put("/d189/rf.mpd", MpdRf("1024-3071"));
            server.Rules.TryRemove("/d189/rfC.bin", out _);
            var o2 = Options("/d189/rf.mpd");
            o2.OutputPath = outPath; o2.Threads = 1; o2.Retries = 0; o2.ResumeOutput = true;
            var r2 = await engine.DownloadAsync(o2, null, default);
            byte[] expV2 = Cat(Cut(pA, 1024, 3072), Cut(pB, 0, 1024), Cut(pC, 0, 1024));
            Check("DASH sidecar fingerprint changes when segment range changes",
                !r1.Ok && r2.Ok && r2.Sha256 == Sha(expV2),
                $"r1ok={r1.Ok} r2ok={r2.Ok} size={r2.Size} exp={expV2.Length}");
        }
        // 14) DASH 两个同输出名并发任务 ReserveOutput 隔离中间文件与 sidecar
        {
            byte[] iA = Mk(1024, 3001), iB = Mk(1024, 3002);
            server.Files["/d189/ccA/init.mp4"] = iA;
            server.Files["/d189/ccB/init.mp4"] = iB;
            var bA = new List<byte[]> { iA };
            var bB = new List<byte[]> { iB };
            for (int k = 1; k <= 4; k++)
            {
                byte[] ba = Mk(65536, 3010 + k), bb = Mk(65536, 3050 + k);
                string pa = $"/d189/ccA/s-{k}.m4s", pb = $"/d189/ccB/s-{k}.m4s";
                server.Files[pa] = ba; server.Files[pb] = bb;
                server.Rules[pa] = new TestServer.FaultRule { DelayMsPerChunk = 40, ChunkBytes = 32768 };
                server.Rules[pb] = new TestServer.FaultRule { DelayMsPerChunk = 40, ChunkBytes = 32768 };
                bA.Add(ba); bB.Add(bb);
            }
            string mA = "<MPD type=\"static\" mediaPresentationDuration=\"PT4S\"><Period><AdaptationSet contentType=\"video\" mimeType=\"video/mp4\">" +
                "<SegmentTemplate initialization=\"init.mp4\" media=\"s-$Number$.m4s\" duration=\"1000\" timescale=\"1000\"/>" +
                "<Representation id=\"v\" bandwidth=\"1000000\"/></AdaptationSet></Period></MPD>";
            Put("/d189/ccA/test.mpd", mA);
            Put("/d189/ccB/test.mpd", mA);
            string dir = Path.Combine(root, "cc_" + Guid.NewGuid().ToString("N"));
            string shared = Path.Combine(dir, "same.mp4");
            var o1 = Options("/d189/ccA/test.mpd", dir);
            var o2 = Options("/d189/ccB/test.mpd", dir);
            o1.OutputPath = shared; o2.OutputPath = shared;
            o1.AutoRename = o2.AutoRename = true;
            o1.EnforceExistsConflict = o2.EnforceExistsConflict = true;
            o1.Threads = o2.Threads = 4;
            var r1Task = engine.DownloadAsync(o1, null, default);
            var r2Task = engine.DownloadAsync(o2, null, default);
            var rr = await Task.WhenAll(r1Task, r2Task);
            var r1 = rr[0]; var r2 = rr[1];
            string hA = Sha(Cat(bA.ToArray())), hB = Sha(Cat(bB.ToArray()));
            bool pairMatch = (r1.Sha256 == hA && r2.Sha256 == hB) || (r1.Sha256 == hB && r2.Sha256 == hA);
            Check("DASH concurrent same-output tasks reserve distinct names",
                r1.Ok && r2.Ok && r1.OutputPath != r2.OutputPath && pairMatch,
                $"p1={Path.GetFileName(r1.OutputPath)} p2={Path.GetFileName(r2.OutputPath)} ok={r1.Ok}/{r2.Ok} err={r1.Error}|{r2.Error}");
        }

        // ---- HLS 连带：o.Retries、206 校验、Speed 实时字节、末轮补拉 ----
        string HlsList(params string[] lines) =>
            "#EXTM3U\n#EXT-X-TARGETDURATION:2\n" + string.Join("\n", lines) + "\n#EXT-X-ENDLIST\n";

        // 15) HLS o.Retries=0 精确 1 次 GET
        {
            byte[] seg = Mk(32768, 3101);
            server.Files["/d189/hr0-seg.ts"] = seg;
            server.Rules["/d189/hr0-seg.ts"] = new TestServer.FaultRule { FailFirst = int.MaxValue, Status = 500 };
            Put("/d189/hr0.m3u8", HlsList("#EXTINF:2,", "hr0-seg.ts"));
            var o = Options("/d189/hr0.m3u8");
            o.Retries = 0;
            var sw = Stopwatch.StartNew();
            var r = await engine.DownloadAsync(o, null, default);
            sw.Stop();
            Check("HLS honours o.Retries=0 (exactly 1 GET on persistent 500)",
                !r.Ok && !r.Cancelled && server.HitsOf("/d189/hr0-seg.ts") == 1,
                $"hits={server.HitsOf("/d189/hr0-seg.ts")} sec={sw.Elapsed.TotalSeconds:0.0}");
        }
        // 16) HLS o.Retries=2 精确 3 次 GET
        {
            byte[] seg = Mk(32768, 3201);
            server.Files["/d189/hr2-seg.ts"] = seg;
            server.Rules["/d189/hr2-seg.ts"] = new TestServer.FaultRule { FailFirst = int.MaxValue, Status = 500 };
            Put("/d189/hr2.m3u8", HlsList("#EXTINF:2,", "hr2-seg.ts"));
            var o = Options("/d189/hr2.m3u8");
            o.Retries = 2;
            var r = await engine.DownloadAsync(o, null, default);
            Check("HLS honours o.Retries=2 (exactly 3 GETs on persistent 500)",
                !r.Ok && !r.Cancelled && server.HitsOf("/d189/hr2-seg.ts") == 3,
                $"hits={server.HitsOf("/d189/hr2-seg.ts")}");
        }
        // 17) HLS 404 快失败不重试
        {
            server.Rules["/d189/h404-missing.ts"] = new TestServer.FaultRule { FailFirst = int.MaxValue, Status = 404 };
            Put("/d189/h404.m3u8", HlsList("#EXTINF:2,", "h404-missing.ts"));
            var o = Options("/d189/h404.m3u8");
            o.Retries = 3;
            var r = await engine.DownloadAsync(o, null, default);
            Check("HLS 404 segment fails fast without retries",
                !r.Ok && !r.Cancelled && server.HitsOf("/d189/h404-missing.ts") == 1,
                $"hits={server.HitsOf("/d189/h404-missing.ts")} err={r.Error}");
        }
        // 18) HLS BYTERANGE 服务器忽略 Range 回 200：读到响应头立即拒绝，不下载全文件也不重试 4 次
        {
            byte[] pack = Mk(256 * 1024, 3301);
            server.Files["/d189/hbyr_pack.ts"] = pack;
            server.Rules["/d189/hbyr_pack.ts"] = new TestServer.FaultRule { IgnoreRange = true };
            Put("/d189/hbyr_bad.m3u8", HlsList(
                "#EXT-X-BYTERANGE:65536@0", "hbyr_pack.ts",
                "#EXT-X-BYTERANGE:65536@131072", "hbyr_pack.ts"));
            var o = Options("/d189/hbyr_bad.m3u8");
            o.Retries = 3; o.Threads = 1;
            var r = await engine.DownloadAsync(o, null, default);
            Check("HLS Range-ignored 200 rejected on headers without body download or retries",
                !r.Ok && !r.Cancelled && server.HitsOf("/d189/hbyr_pack.ts") == 1,
                $"hits={server.HitsOf("/d189/hbyr_pack.ts")} err={r.Error}");
        }
        // 19) HLS BYTERANGE 正常 206 服务器正常工作（防误伤正例）
        {
            byte[] pack = Mk(256 * 1024, 3401);
            server.Files["/d189/hbyr_ok_pack.ts"] = pack;
            Put("/d189/hbyr_ok.m3u8", HlsList(
                "#EXT-X-BYTERANGE:65536@0", "hbyr_ok_pack.ts",
                "#EXT-X-BYTERANGE:65536@131072", "hbyr_ok_pack.ts"));
            byte[] expected = Cat(Cut(pack, 0, 65536), Cut(pack, 131072, 196608));
            var o = Options("/d189/hbyr_ok.m3u8");
            o.Threads = 1;
            var r = await engine.DownloadAsync(o, null, default);
            bool rangesOk = server.RecordedRanges.Any(x => x == "/d189/hbyr_ok_pack.ts bytes=0-65535") &&
                            server.RecordedRanges.Any(x => x == "/d189/hbyr_ok_pack.ts bytes=131072-196607");
            Check("HLS BYTERANGE with valid 206 slices downloads exact bytes",
                r.Ok && r.Sha256 == Sha(expected) && rangesOk,
                $"size={r.Size} rangesOk={rangesOk} err={r.Error}");
        }
        // 20) HLS 慢分片下载中 Speed/Done 实时刷新（不等到整片完成才跳变）
        {
            byte[] s1 = Mk(128 * 1024, 3501), s2 = Mk(128 * 1024, 3502);
            server.Files["/d189/hs-0.ts"] = s1;
            server.Files["/d189/hs-1.ts"] = s2;
            server.Rules["/d189/hs-0.ts"] = new TestServer.FaultRule { DelayMsPerChunk = 100, ChunkBytes = 8192 };
            server.Rules["/d189/hs-1.ts"] = new TestServer.FaultRule { DelayMsPerChunk = 100, ChunkBytes = 8192 };
            Put("/d189/hs.m3u8", HlsList("#EXTINF:2,", "hs-0.ts", "#EXTINF:2,", "hs-1.ts"));
            var ticks = new List<DownloadProgress>();
            var gate = new object();
            var prog = new SyncProgress(p => { lock (gate) ticks.Add(p); });
            var o = Options("/d189/hs.m3u8");
            o.Threads = 1;
            var r = await engine.DownloadAsync(o, prog, default);
            List<DownloadProgress> snap;
            lock (gate) snap = ticks.ToList();
            int midTicks = snap.Count(t => t.Done > 0 && t.Done < 128 * 1024 && t.Speed > 0);
            Check("HLS reports live Done and Speed during slow segment",
                r.Ok && r.Sha256 == Sha(Cat(s1, s2)) && midTicks >= 2,
                $"midTicks={midTicks} totalTicks={snap.Count} err={r.Error}");
        }
        // 21) HLS 坏分片主轮重试耗尽后进入末轮集中补拉
        {
            byte[] s0 = Mk(32768, 3601), s1 = Mk(32768, 3602), s2 = Mk(32768, 3603);
            server.Files["/d189/hdf-0.ts"] = s0;
            server.Files["/d189/hdf-1.ts"] = s1;
            server.Files["/d189/hdf-2.ts"] = s2;
            server.Rules["/d189/hdf-0.ts"] = new TestServer.FaultRule { FailFirst = 2, Status = 500 };
            Put("/d189/hdf.m3u8", HlsList("#EXTINF:2,", "hdf-0.ts", "#EXTINF:2,", "hdf-1.ts", "#EXTINF:2,", "hdf-2.ts"));
            var o = Options("/d189/hdf.m3u8");
            o.Retries = 2; o.Threads = 1;
            var r = await engine.DownloadAsync(o, null, default);
            Check("HLS deferred transient segment recovers at queue tail within retry budget",
                r.Ok && r.Sha256 == Sha(Cat(s0, s1, s2)) && server.HitsOf("/d189/hdf-0.ts") == 3 &&
                o.Notes.Any(n => n.Contains("retry pass", StringComparison.OrdinalIgnoreCase)),
                $"hits={server.HitsOf("/d189/hdf-0.ts")} err={r.Error}");
        }
        // 22) DownloadManager CleanupTemps：取消时清 DASH sidecar 与中间文件，暂停保留
        {
            var mgr = new DownloadManager(persist: false);
            try
            {
                string basePath = Path.Combine(root, "cleanup_dash_" + Guid.NewGuid().ToString("N"), "out.mp4");
                Directory.CreateDirectory(Path.GetDirectoryName(basePath)!);
                string[] sidecars =
                {
                    basePath + ".lensing-dash",
                    basePath + ".video.mp4.lensing-dash",
                    basePath + ".audio.m4a.lensing-dash"
                };
                string[] temps =
                {
                    basePath + ".video.mp4",
                    basePath + ".audio.m4a",
                    basePath + ".assembling",
                    basePath + ".video.mp4.assembling"
                };
                void MakeArtifacts()
                {
                    foreach (var d in sidecars) { Directory.CreateDirectory(d); File.WriteAllBytes(Path.Combine(d, "seg_00000.bin"), new byte[10]); }
                    foreach (var f in temps) File.WriteAllBytes(f, new byte[10]);
                }
                bool AllArtifactsPresent() => sidecars.All(Directory.Exists) && temps.All(File.Exists);
                bool AllArtifactsGone() => sidecars.All(d => !Directory.Exists(d)) && temps.All(f => !File.Exists(f));

                MakeArtifacts();
                var task = mgr.Add(new TaskRequest { Url = server.Url + "/a/f.bin", Dir = Path.GetDirectoryName(basePath)!, Name = "out.mp4", Start = false });
                task.OutputPath = basePath;
                mgr.Pause(task);
                bool keptOnPause = task.State == TaskState.Paused && AllArtifactsPresent();
                mgr.Cancel(task);
                bool goneOnCancel = task.State == TaskState.Cancelled && AllArtifactsGone();
                mgr.Shutdown();
                Check("CleanupTemps removes DASH sidecars/temps on Cancel and keeps them on Pause",
                    keptOnPause && goneOnCancel, $"keptOnPause={keptOnPause} goneOnCancel={goneOnCancel}");
            }
            finally { mgr.Shutdown(); }
        }
    }

    // ---- 1.8.10 HTTP/2 高上限包（1 MiB 流窗口 + 可控 K 客户端 TCP 池） ----
    {
        void H2SetOpt(DownloadOptions opt, string prop, object val)
        {
            typeof(DownloadOptions).GetProperty(prop, BindingFlags.Public | BindingFlags.Instance)?.SetValue(opt, val);
        }
        object? H2GetOpt(DownloadOptions opt, string prop) =>
            typeof(DownloadOptions).GetProperty(prop, BindingFlags.Public | BindingFlags.Instance)?.GetValue(opt);
        object? H2CallStatic(string name, params object?[] args)
        {
            var m = typeof(DownloadEngine).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .FirstOrDefault(x => x.Name == name && x.GetParameters().Length == args.Length);
            return m?.Invoke(null, args);
        }
        HttpClient? CreateViaFactory(DownloadOptions opt)
        {
            var m = typeof(DownloadEngine).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .FirstOrDefault(x => x.Name == "CreateClient" && x.GetParameters().Length >= 2);
            return m?.Invoke(null, new object?[] { opt, 8, true, false }) as HttpClient;
        }
        int? HandlerWindowKiB(DownloadOptions opt)
        {
            using var client = CreateViaFactory(opt);
            if (client == null) return null;
            FieldInfo? hField = null;
            for (Type? bt = typeof(HttpClient); bt != null && hField == null; bt = bt.BaseType)
                hField = bt.GetField("_handler", BindingFlags.Instance | BindingFlags.NonPublic);
            if (hField?.GetValue(client) is SocketsHttpHandler sh)
                return (int)(sh.InitialHttp2StreamWindowSize / 1024);
            return null;
        }

        int defWin = H2GetOpt(new DownloadOptions(), "Http2StreamWindowKiB") is int dw ? dw : -1;
        int? hWinDefault = HandlerWindowKiB(new DownloadOptions());
        var opt512 = new DownloadOptions();
        H2SetOpt(opt512, "Http2StreamWindowKiB", 512);
        int? hWin512 = HandlerWindowKiB(opt512);
        int r100 = H2CallStatic("ResolveHttp2WindowBytes", 100) is int a100 ? a100 : -1;
        int r1 = H2CallStatic("ResolveHttp2WindowBytes", 1) is int a1 ? a1 : -1;
        Check("HTTP/2 stream window defaults to 1 MiB and clamps custom KiB",
            defWin == 1024 && hWinDefault == 1024 && hWin512 == 512 && r100 == 96 * 1024 && r1 == 64 * 1024,
            $"defOpt={defWin} defHandlerKiB={hWinDefault} custom512={hWin512} r100={r100} r1={r1}");

        long MiB(long n) => n * 1024L * 1024L;
        Func<int, int, string, long, int, int, long, int> Policy() => (cfg, maj, url, sz, th, parts, lim) =>
            H2CallStatic("ResolveHttp2PoolSize", cfg, maj, url, sz, th, parts, lim) is int k ? k : -1;
        var P = Policy();
        const string H2Url = "https://127.0.0.1:1/f.bin";
        bool autoTableOk = H2CallStatic("ResolveHttp2PoolSize", -1, 2, H2Url, MiB(64), 8, 32, 0L) is int a &&
            a == 4
            && P(-1, 2, H2Url, MiB(64), 4, 32, 0) == 2
            && P(-1, 2, H2Url, MiB(64), 3, 32, 0) == 1
            && P(-1, 2, H2Url, MiB(64), 16, 32, 0) == 4
            && P(-1, 2, H2Url, MiB(8), 8, 32, 0) == 1
            && P(-1, 2, H2Url, MiB(64), 8, 32, 512 * 1024) == 1
            && P(-1, 2, H2Url, MiB(64), 8, 2, 0) == 1
            && P(-1, 1, H2Url, MiB(64), 8, 32, 0) == 1
            && P(-1, 3, H2Url, MiB(64), 8, 32, 0) == 1;
        Check("HTTP/2 pool auto policy selects K only for eligible HTTP/2 tasks",
            autoTableOk, $"policyPresent={H2CallStatic("ResolveHttp2PoolSize", -1, 2, H2Url, MiB(64), 8, 32, 0L) != null}");

        bool expTableOk =
            P(6, 2, H2Url, MiB(1), 8, 10, 100 * 1024) == 6 &&
            P(8, 2, H2Url, MiB(64), 4, 20, 0) == 4 &&
            P(8, 2, H2Url, MiB(64), 8, 3, 0) == 3 &&
            P(8, 2, H2Url, MiB(64), 8, 1, 0) == 1 &&
            P(4, 1, H2Url, MiB(64), 8, 20, 0) == 1 &&
            P(0, 2, H2Url, MiB(64), 8, 20, 0) == 1 &&
            P(1, 2, H2Url, MiB(64), 8, 20, 0) == 1;
        Check("HTTP/2 pool explicit size policy clamps by threads/parts and ignores HTTP/1.1",
            expTableOk, $"explicitOk={expTableOk}");

        // 本地真 TLS HTTP/2 服务器 + 仅测试进程内严格 Thumbprint 匹配的证书信任回调（绝不写系统证书库）。
        using var h2srv = await LocalH2Server.StartAsync();
        byte[] h2Expected = h2srv.Data;
        string h2Sha = Sha(h2Expected);
        var hookField = typeof(DownloadEngine).GetProperty("OnCreateHandlerForTests",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        bool hookPresent = hookField != null;
        Action<SocketsHttpHandler>? prevHook = hookField?.GetValue(null) as Action<SocketsHttpHandler>;
        try
        {
            hookField?.SetValue(null, (Action<SocketsHttpHandler>)(h =>
            {
                h.SslOptions.RemoteCertificateValidationCallback = (sender, cert, chain, policyErrors) =>
                    cert is X509Certificate2 c2 && string.Equals(c2.Thumbprint, h2srv.CertThumbprint, StringComparison.OrdinalIgnoreCase);
            }));

            DownloadOptions H2Opt() => new DownloadOptions
            {
                Url = h2srv.Url + "/h2big.bin",
                Dir = Path.Combine(root, "h2_" + Guid.NewGuid().ToString("N")),
                Threads = 8,
                ChunkKiB = 1024,
                Retries = 2
            };

            // 4) auto 默认开启 K=4 TCP 池
            h2srv.PerTcpCapBps = 4 * 1024 * 1024;
            await h2srv.ResetAsync();
            var oAuto = H2Opt();
            var rAuto = await engine.DownloadAsync(oAuto, null, default);
            bool noteAuto4 = oAuto.Notes.Any(n => n.Contains("HTTP/2 pool: 4 TCP", StringComparison.Ordinal));
            Check("HTTP/2 auto pool opens exact 4 TCP connections on h2 server",
                rAuto.Ok && rAuto.Sha256 == h2Sha && h2srv.PartPeakTcp == 4 && noteAuto4,
                $"hook={hookPresent} ok={rAuto.Ok} peakTcp={h2srv.PartPeakTcp} note={noteAuto4} sec={rAuto.Seconds:0.00} err={rAuto.Error}");

            // 5) off（Http2PoolSize=1）单连接多路复用仍 1 条 TCP（且服务器每 TCP 4 MiB/s 限速生效约 4s）
            h2srv.PerTcpCapBps = 4 * 1024 * 1024;
            await h2srv.ResetAsync();
            var oOff = H2Opt();
            H2SetOpt(oOff, "Http2PoolSize", 1);
            var rOff = await engine.DownloadAsync(oOff, null, default);
            Check("HTTP/2 pool off mode keeps single multiplexed TCP connection",
                rOff.Ok && rOff.Sha256 == h2Sha && h2srv.PartPeakTcp == 1 && rOff.Seconds > 2.8 && !oOff.Notes.Any(n => n.Contains("HTTP/2 pool:")),
                $"ok={rOff.Ok} peakTcp={h2srv.PartPeakTcp} sec={rOff.Seconds:0.00} err={rOff.Error}");

            // 6) auto 池吞吐显著高于单连接 mux（单 TCP 限速下应 < mux 时间的 45%）
            h2srv.PerTcpCapBps = 4 * 1024 * 1024;
            await h2srv.ResetAsync();
            var oFast = H2Opt();
            var rFast = await engine.DownloadAsync(oFast, null, default);
            Check("HTTP/2 auto pool lifts throughput ceiling under per-TCP cap",
                rFast.Ok && rFast.Sha256 == h2Sha && rFast.Seconds < rOff.Seconds * 0.45 && rFast.Seconds < 2.5,
                $"poolSec={rFast.Seconds:0.00} muxSec={rOff.Seconds:0.00} ratio={(rOff.Seconds > 0 ? rFast.Seconds / rOff.Seconds : -1):0.00}");

            // 7) 显式 Http2PoolSize=6 精确开 6 条 TCP
            h2srv.PerTcpCapBps = 0;
            await h2srv.ResetAsync();
            var oExp6 = H2Opt();
            oExp6.ChunkKiB = 512;
            H2SetOpt(oExp6, "Http2PoolSize", 6);
            var rExp6 = await engine.DownloadAsync(oExp6, null, default);
            Check("Explicit HTTP/2 pool size 6 opens exact 6 TCP connections",
                rExp6.Ok && rExp6.Sha256 == h2Sha && h2srv.PartPeakTcp == 6 &&
                oExp6.Notes.Any(n => n.Contains("HTTP/2 pool: 6 TCP", StringComparison.Ordinal)),
                $"ok={rExp6.Ok} peakTcp={h2srv.PartPeakTcp} err={rExp6.Error}");

            // 8) 显式池大于剩余分片数时按分片数封顶（4 个分片只开 4 条 TCP）
            await h2srv.ResetAsync();
            var oCap = H2Opt();
            oCap.ChunkKiB = 4096; // 16 MiB / 4 MiB = 4 个分片
            H2SetOpt(oCap, "Http2PoolSize", 12);
            var rCap = await engine.DownloadAsync(oCap, null, default);
            Check("Explicit HTTP/2 pool is capped by remaining part count",
                rCap.Ok && rCap.Sha256 == h2Sha && h2srv.PartPeakTcp == 4 &&
                oCap.Notes.Any(n => n.Contains("HTTP/2 pool: 4 TCP", StringComparison.Ordinal)),
                $"ok={rCap.Ok} peakTcp={h2srv.PartPeakTcp} err={rCap.Error}");

            // 9) 多 TCP 池共享手动 Cookie 与 If-Range 校验头（跨池客户端一致）
            h2srv.RequireCookie = "sess=keep";
            h2srv.ResetRequestStats();
            await h2srv.ResetAsync();
            var oCookie = H2Opt();
            oCookie.Cookie = "sess=keep";
            H2SetOpt(oCookie, "Http2PoolSize", 4);
            var rCookie = await engine.DownloadAsync(oCookie, null, default);
            Check("HTTP/2 pool carries manual Cookie and If-Range on every part across all TCP connections",
                rCookie.Ok && rCookie.Sha256 == h2Sha && h2srv.PartPeakTcp == 4 &&
                h2srv.PartRangeRequests >= 16 && h2srv.MissingCookieRequests == 0 &&
                h2srv.PartIfRangeCount == h2srv.PartRangeRequests,
                $"peakTcp={h2srv.PartPeakTcp} parts={h2srv.PartRangeRequests} ifRange={h2srv.PartIfRangeCount} missCookie={h2srv.MissingCookieRequests} ok={rCookie.Ok}");
            h2srv.RequireCookie = "";

            // 10) 用户 --limit 时限速下 auto 池不启用（保持 1 条 TCP），且整体限速仍生效
            h2srv.PerTcpCapBps = 0;
            await h2srv.ResetAsync();
            var oLim = H2Opt();
            oLim.LimitBytesPerSec = 8 * 1024 * 1024;
            var rLim = await engine.DownloadAsync(oLim, null, default);
            Check("HTTP/2 auto pool stays off under user rate limit and honours cap",
                rLim.Ok && rLim.Sha256 == h2Sha && h2srv.PartPeakTcp == 1 && rLim.Seconds >= 1.6,
                $"ok={rLim.Ok} peakTcp={h2srv.PartPeakTcp} sec={rLim.Seconds:0.00}");

            // 11) 手动取消多 TCP 池下载及时停止且不残留后台连接
            h2srv.PerTcpCapBps = 2 * 1024 * 1024;
            await h2srv.ResetAsync();
            var oCancel = H2Opt();
            H2SetOpt(oCancel, "Http2PoolSize", 4);
            using var cancelCts = new CancellationTokenSource();
            var cancelTask = engine.DownloadAsync(oCancel, null, cancelCts.Token);
            var swC = Stopwatch.StartNew();
            while (swC.Elapsed.TotalSeconds < 5 && h2srv.PartPeakTcp < 4 && !cancelTask.IsCompleted)
                await Task.Delay(50);
            bool sawFourTcp = h2srv.PartPeakTcp >= 4;
            cancelCts.Cancel();
            var rCancel = await cancelTask;
            double cancelElapsed = swC.Elapsed.TotalSeconds;
            await Task.Delay(500);
            Check("Cancelling HTTP/2 pool download stops promptly with no lingering connections",
                sawFourTcp && rCancel.Cancelled && rCancel.ExitCode == 130 && cancelElapsed < 8 && h2srv.ActiveTcp == 0,
                $"saw4={sawFourTcp} cancelled={rCancel.Cancelled} exit={rCancel.ExitCode} elapsed={cancelElapsed:0.00} activeAfter={h2srv.ActiveTcp}");
        }
        finally
        {
            hookField?.SetValue(null, prevHook);
        }
        h2srv.PerTcpCapBps = 0;

        // 12) 普通 HTTP/1.1 任务显式设池也不启用 HTTP/2 池
        var oH1 = Options("/a/f.bin");
        oH1.Threads = 4;
        H2SetOpt(oH1, "Http2PoolSize", 8);
        var rH1 = await engine.DownloadAsync(oH1, null, default);
        Check("HTTP/1.1 task never activates HTTP/2 pool even when explicitly set",
            rH1.Ok && rH1.Sha256 == Sha(server.FileA) && !oH1.Notes.Any(n => n.Contains("HTTP/2 pool:", StringComparison.Ordinal)),
            $"ok={rH1.Ok} notes={string.Join("|", oH1.Notes)}");
    }

    // ---- 1.8.11 边界正确性与收尾加固包 ----
    {
        System.Reflection.MethodInfo? FindStatic(Type t, string name, int nParams) =>
            t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == name && m.GetParameters().Length == nParams);
        object? InvokeStatic(Type t, string name, params object?[] args)
        {
            var m = FindStatic(t, name, args.Length);
            try { return m?.Invoke(null, args); }
            catch (TargetInvocationException tie) { throw tie.InnerException ?? tie; }
        }

        // 1) NO_PROXY 域名后缀/精确主机/端口规则
        string[] proxyEnvKeys = { "HTTPS_PROXY", "https_proxy", "HTTP_PROXY", "http_proxy", "ALL_PROXY", "all_proxy", "NO_PROXY", "no_proxy" };
        var savedProxyEnv = new Dictionary<string, string?>();
        foreach (var k in proxyEnvKeys) savedProxyEnv[k] = Environment.GetEnvironmentVariable(k);
        try
        {
            foreach (var k in proxyEnvKeys) Environment.SetEnvironmentVariable(k, null);
            Environment.SetEnvironmentVariable("HTTPS_PROXY", "http://127.0.0.1:17890");
            Environment.SetEnvironmentVariable("NO_PROXY", ".example.com,exact.test,example.org:8443,10.1.2.3");
            var p = InvokeStatic(typeof(DownloadEngine), "DetectSystemProxy") as IWebProxy;
            bool caseA = p != null
                && p.IsBypassed(new Uri("https://sub.example.com/a"))
                && p.IsBypassed(new Uri("https://example.com/a"))
                && !p.IsBypassed(new Uri("https://notexample.com/a"))
                && p.IsBypassed(new Uri("https://exact.test/"))
                && p.IsBypassed(new Uri("https://sub.exact.test/")) == false
                && p.IsBypassed(new Uri("https://example.org:8443/a"))
                && !p.IsBypassed(new Uri("https://example.org:443/a"))
                && p.IsBypassed(new Uri("https://10.1.2.3/a"))
                && !p.IsBypassed(new Uri("https://10.1.2.4/a"))
                && p.GetProxy(new Uri("https://sub.example.com/a")).Equals(new Uri("https://sub.example.com/a"));

            // 2) NO_PROXY=* 与 Windows ProxyOverride 格式转换
            Environment.SetEnvironmentVariable("NO_PROXY", "*");
            var pAll = InvokeStatic(typeof(DownloadEngine), "DetectSystemProxy") as IWebProxy;
            bool starOk = pAll != null && pAll.IsBypassed(new Uri("https://anything.example.net/x"));

            string[]? overrideList = InvokeStatic(typeof(DownloadEngine), "BuildProxyBypassList", "*.foo.com;bar.test:8080;<local>") as string[];
            bool overrideOk = false;
            if (overrideList != null)
            {
                var wp = new WebProxy(new Uri("http://127.0.0.1:17890"), true, overrideList);
                overrideOk = wp.IsBypassed(new Uri("http://sub.foo.com/"))
                    && wp.IsBypassed(new Uri("http://bar.test:8080/"))
                    && !wp.IsBypassed(new Uri("http://bar.test:80/"))
                    && !wp.IsBypassed(new Uri("http://other.com/"));
            }
            Check("Proxy NO_PROXY domain/port rules and wildcard bypass work",
                caseA && starOk, $"caseA={caseA} starOk={starOk}");
            Check("ProxyOverride BypassList conversion handles *.domain, port and <local>",
                overrideOk, $"overrideList={overrideList?.Length.ToString() ?? "null"} overrideOk={overrideOk}");
        }
        finally
        {
            foreach (var k in proxyEnvKeys) Environment.SetEnvironmentVariable(k, savedProxyEnv[k]);
        }

        // 3) IsAuthExpiredError 纯判定（401/403 是，路径含 403 不是）
        Func<string?, bool> AuthPred = s => InvokeStatic(typeof(DownloadManager), "IsAuthExpiredError", s) is bool b && b;
        Check("IsAuthExpiredError matches HTTP 401/403 tokens and ignores path containing 403",
            AuthPred("无法获取链接（HTTP 403）") && AuthPred("HTTP 401 Unauthorized") && AuthPred("HTTP/1.1 403 Forbidden")
            && !AuthPred("cannot open C:\\403\\notes.bin") && !AuthPred("HTTP 4030") && !AuthPred("HTTP 500 Internal")
            && !AuthPred(null) && !AuthPred(""),
            "authPred table");

        // 4) 401 触发一次解析刷新并用新链接成功下载
        {
            string badPath = "/e401/expired.bin", freshPath = "/e401/fresh.bin";
            byte[] freshBytes = new byte[64 * 1024];
            new Random(4101).NextBytes(freshBytes);
            server.Files[freshPath] = freshBytes;
            server.Rules[badPath] = new TestServer.FaultRule { FailFirst = int.MaxValue, Status = 401 };
            int resolveCalls = 0;
            Resolver.RunAsyncHook = (url, cookie, pw, cmd, ct, useProxy) =>
            {
                Interlocked.Increment(ref resolveCalls);
                var rr = new ResolveResult { Handled = true };
                rr.Files.Add(new ResolvedFile { Url = server.Url + freshPath, FileName = "e401_out.bin" });
                return Task.FromResult(rr);
            };
            string ddir = Path.Combine(root, "e401_" + Guid.NewGuid().ToString("N"));
            var mgr = new DownloadManager(persist: false);
            try
            {
                var task = mgr.Add(new TaskRequest
                {
                    Url = server.Url + badPath, Dir = ddir, Name = "e401_out.bin",
                    ResolveUrl = "https://pan.test/share/401", Threads = 2, Start = true, ExplicitName = true
                });
                var deadline = DateTime.UtcNow.AddSeconds(15);
                while (DateTime.UtcNow < deadline && task.State is not (TaskState.Done or TaskState.Error or TaskState.Cancelled))
                    await Task.Delay(50);
                string outFile = string.IsNullOrEmpty(task.OutputPath) ? Path.Combine(ddir, "e401_out.bin") : task.OutputPath;
                string gotHash = File.Exists(outFile) ? Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(outFile))).ToLowerInvariant() : "";
                Check("Manager refreshes expired HTTP 401 direct link once and succeeds",
                    task.State == TaskState.Done && gotHash == Sha(freshBytes) && resolveCalls == 1,
                    $"state={task.State} calls={resolveCalls} msg={task.Message}");
                mgr.Shutdown();
            }
            finally { Resolver.ResetHooks(); mgr.Shutdown(); }
        }

        // 5) 持续 403 最多自动刷新 2 次（首发 1 + 刷新 2 = 3 次引擎尝试）后失败
        {
            string p403 = "/p403/always.bin";
            byte[] b = new byte[32 * 1024];
            new Random(4201).NextBytes(b);
            server.Files[p403] = b;
            server.Rules[p403] = new TestServer.FaultRule { FailFirst = int.MaxValue, Status = 403 };
            int calls = 0;
            Resolver.RunAsyncHook = (url, cookie, pw, cmd, ct, useProxy) =>
            {
                int n = Interlocked.Increment(ref calls);
                var rr = new ResolveResult { Handled = true };
                rr.Files.Add(new ResolvedFile { Url = server.Url + p403 + "?v=" + n, FileName = "p403_out.bin" });
                return Task.FromResult(rr);
            };
            string ddir = Path.Combine(root, "p403_" + Guid.NewGuid().ToString("N"));
            var mgr = new DownloadManager(persist: false);
            try
            {
                var task = mgr.Add(new TaskRequest
                {
                    Url = server.Url + p403 + "?v=0", Dir = ddir, Name = "p403_out.bin",
                    ResolveUrl = "https://pan.test/share/403", Threads = 1, ChunkKiB = 16, Start = true, ExplicitName = true
                });
                var deadline = DateTime.UtcNow.AddSeconds(30);
                while (DateTime.UtcNow < deadline && task.State is not (TaskState.Error or TaskState.Cancelled))
                    await Task.Delay(100);
                await Task.Delay(300);
                int distinctQueries = server.RawUrls
                    .Where(u => u.StartsWith(p403 + "?", StringComparison.Ordinal))
                    .Select(u => u.Substring(p403.Length))
                    .Distinct().Count();
                Check("Persistent HTTP 403 refresh is bounded to 2 refreshes (3 attempts)",
                    task.State == TaskState.Error && calls == 2 && distinctQueries == 3,
                    $"state={task.State} resolveCalls={calls} distinctQueryUrls={distinctQueries}");
                mgr.Shutdown();
            }
            finally { Resolver.ResetHooks(); mgr.Shutdown(); }
        }

        // 6) Pair Clone 字段完整（鉴权、自适应线程、HTTP/2 参数）
        {
            var src = new DownloadOptions
            {
                Url = "https://example.test/v", AuthUser = "u", AuthPass = "p",
                Threads = 8, ThreadsMin = 2, ThreadsMax = 16, Retries = 3
            };
            src.GetType().GetProperty("Http2PoolSize")?.SetValue(src, 4);
            src.GetType().GetProperty("Http2StreamWindowKiB")?.SetValue(src, 512);
            var m = typeof(DownloadEngine).GetMethod("Clone", BindingFlags.NonPublic | BindingFlags.Static);
            var c = m?.Invoke(null, new object[] { src }) as DownloadOptions;
            int h2p = c?.GetType().GetProperty("Http2PoolSize")?.GetValue(c) is int a ? a : -1;
            int h2w = c?.GetType().GetProperty("Http2StreamWindowKiB")?.GetValue(c) is int b ? b : -1;
            Check("Pair Clone preserves auth, adaptive thread and HTTP/2 settings",
                c != null && c.AuthUser == "u" && c.AuthPass == "p" && c.ThreadsMin == 2 && c.ThreadsMax == 16 && h2p == 4 && h2w == 512,
                $"auth={c?.AuthUser}/{c?.AuthPass} thMinMax={c?.ThreadsMin}/{c?.ThreadsMax} h2={h2p}/{h2w}");
        }

        // 7) Pair 音轨下载中途取消：已下完的视频轨保留在固定缓存目录，下次续传 0 重下视频
        {
            string oldNoFfmpeg = Environment.GetEnvironmentVariable("LENSING_NO_FFMPEG");
            Environment.SetEnvironmentVariable("LENSING_NO_FFMPEG", "1");
            try
            {
                string vp = "/pcache/video.m4s", ap = "/pcache/audio.m4s";
                byte[] vb = new byte[256 * 1024], ab = new byte[128 * 1024];
                new Random(7101).NextBytes(vb); new Random(7102).NextBytes(ab);
                server.Files[vp] = vb; server.Files[ap] = ab;
                server.Rules[ap] = new TestServer.FaultRule { DelayMsPerChunk = 100, ChunkBytes = 16384 };
                string dir = Path.Combine(root, "pair_c_" + Guid.NewGuid().ToString("N"));
                string outp = Path.Combine(dir, "pair.mp4");
                string sidecar = outp + ".lensing-pair";
                using var cts = new CancellationTokenSource();
                var prog = new SyncProgress(p => { if (p.Note == "音频轨" && p.Done >= 16384 && !cts.IsCancellationRequested) cts.Cancel(); });
                var o1 = new DownloadOptions { Url = server.Url + vp, AudioUrl = server.Url + ap, Dir = dir, OutputPath = outp, Threads = 2, ChunkKiB = 64 };
                var r1 = await engine.DownloadAsync(o1, prog, cts.Token);
                string? cachedVideo = Directory.Exists(sidecar)
                    ? Directory.GetFiles(sidecar, "video*", SearchOption.TopDirectoryOnly).FirstOrDefault(f => new FileInfo(f).Length == vb.Length)
                    : null;
                server.Rules.TryRemove(ap, out _);
                int vHitsBefore = server.HitsOf(vp);
                var o2 = new DownloadOptions { Url = server.Url + vp, AudioUrl = server.Url + ap, Dir = dir, OutputPath = outp, Threads = 2, ChunkKiB = 64, ResumeOutput = true };
                var r2 = await engine.DownloadAsync(o2, null, default);
                string vRangeBefore2 = string.Join(",", server.RecordedRanges.Where(x => x.StartsWith(vp + " ", StringComparison.Ordinal)).OrderBy(x => x));
                string audioKeep = Path.Combine(dir, "pair.audio.m4s");
                bool audioKeptOk = File.Exists(audioKeep) && Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(audioKeep))).ToLowerInvariant() == Sha(ab);
                string vRangeAfter2 = string.Join(",", server.RecordedRanges.Where(x => x.StartsWith(vp + " ", StringComparison.Ordinal)).OrderBy(x => x));
                Check("Pair pause during audio keeps finished video track for resume without re-downloading it",
                    !r1.Ok && r1.Cancelled && cachedVideo != null && r2.Ok && r2.Sha256 == Sha(vb) && vHitsBefore > 0 && server.HitsOf(vp) == vHitsBefore && audioKeptOk && !Directory.Exists(sidecar),
                    $"r1cancel={r1.Cancelled} cachedV={(cachedVideo != null)} vHits={vHitsBefore}->{server.HitsOf(vp)} r2ok={r2.Ok} audioOk={audioKeptOk} sideGone={!Directory.Exists(sidecar)}");
            }
            finally { Environment.SetEnvironmentVariable("LENSING_NO_FFMPEG", oldNoFfmpeg); server.Rules.TryRemove("/pcache/audio.m4s", out _); }
        }

        // 8) 无 ffmpeg 回退：WebM 视频源不伪装成 .mp4，按真实容器后缀保存视频与音频
        {
            string oldNoFfmpeg = Environment.GetEnvironmentVariable("LENSING_NO_FFMPEG");
            Environment.SetEnvironmentVariable("LENSING_NO_FFMPEG", "1");
            try
            {
                string vp = "/pfake/video.webm", ap = "/pfake/audio.m4a";
                byte[] vb = new byte[256 * 1024], ab = new byte[32 * 1024];
                new Random(8101).NextBytes(vb); new Random(8102).NextBytes(ab);
                server.Files[vp] = vb; server.Files[ap] = ab;
                string dir = Path.Combine(root, "pfake_" + Guid.NewGuid().ToString("N"));
                string requested = Path.Combine(dir, "merge_fake.mp4");
                var o = new DownloadOptions { Url = server.Url + vp, AudioUrl = server.Url + ap, Dir = dir, OutputPath = requested, Threads = 2 };
                var r = await engine.DownloadAsync(o, null, default);
                string ext = r.OutputPath.Length > 0 ? Path.GetExtension(r.OutputPath).ToLowerInvariant() : "";
                string stem = Path.GetFileNameWithoutExtension(r.OutputPath);
                string audioKeep = Path.Combine(dir, stem + ".audio.m4s");
                bool aOk = File.Exists(audioKeep) && Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(audioKeep))).ToLowerInvariant() == Sha(ab);
                string vHash = File.Exists(r.OutputPath) ? Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(r.OutputPath))).ToLowerInvariant() : "";
                Check("Pair no-ffmpeg fallback keeps true .webm extension instead of fake .mp4",
                    r.Ok && ext == ".webm" && vHash == Sha(vb) && aOk && r.Note.Contains("ffmpeg", StringComparison.OrdinalIgnoreCase)
                    && !Directory.Exists(requested + ".lensing-pair"),
                    $"ext={ext} rOk={r.Ok} aOk={aOk} note={r.Note} err={r.Error}");
            }
            finally { Environment.SetEnvironmentVariable("LENSING_NO_FFMPEG", oldNoFfmpeg); }
        }

        // 9) CleanupTemps 纳入 .lensing-pair 与 .muxing.mp4（取消清、暂停留）
        {
            var mgr = new DownloadManager(persist: false);
            try
            {
                string bp = Path.Combine(root, "clean_pair_" + Guid.NewGuid().ToString("N"), "x.mp4");
                Directory.CreateDirectory(Path.GetDirectoryName(bp)!);
                string pairDir = bp + ".lensing-pair", muxFile = bp + ".muxing.mp4";
                Directory.CreateDirectory(pairDir); File.WriteAllBytes(Path.Combine(pairDir, "video.m4s"), new byte[10]);
                File.WriteAllBytes(muxFile, new byte[10]);
                var task = mgr.Add(new TaskRequest { Url = server.Url + "/a/f.bin", Dir = Path.GetDirectoryName(bp)!, Name = "x.mp4", Start = false });
                task.OutputPath = bp;
                mgr.Pause(task);
                bool kept = Directory.Exists(pairDir) && File.Exists(muxFile);
                mgr.Cancel(task);
                bool gone = !Directory.Exists(pairDir) && !File.Exists(muxFile);
                mgr.Shutdown();
                Check("CleanupTemps removes .lensing-pair and .muxing.mp4 on Cancel and keeps on Pause",
                    kept && gone, $"kept={kept} gone={gone}");
            }
            finally { mgr.Shutdown(); }
        }

        // 10) Remove 运行中任务：worker 退出后清理孤儿 .lensing 目录（不与打开句柄抢删）
        {
            server.Slow = true;
            var mgr = new DownloadManager(persist: false);
            try
            {
                string ddir = Path.Combine(root, "rm_live_" + Guid.NewGuid().ToString("N"));
                var task = mgr.Add(new TaskRequest
                {
                    Url = server.Url + "/a/f.bin", Dir = ddir, Name = "rm_live.bin",
                    Threads = 1, ChunkKiB = 512, Start = true, ExplicitName = true
                });
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (DateTime.UtcNow < deadline &&
                       (string.IsNullOrEmpty(task.OutputPath) || !Directory.Exists(task.OutputPath + ".lensing")))
                    await Task.Delay(50);
                string sidecar = task.OutputPath + ".lensing";
                while (DateTime.UtcNow < deadline &&
                       (!Directory.Exists(sidecar) || Directory.GetFiles(sidecar, "*.bin").Length == 0))
                    await Task.Delay(50);
                await Task.Delay(200); // 确保确实处于在途下载中
                mgr.Remove(task, false);
                bool removedFromList = !mgr.Snapshot().Any(t => t.Id == task.Id);
                var waitClean = DateTime.UtcNow.AddSeconds(6);
                while (DateTime.UtcNow < waitClean && Directory.Exists(sidecar))
                    await Task.Delay(100);
                bool sidecarGone = !Directory.Exists(sidecar);
                await Task.Delay(500);
                bool stillGone = !Directory.Exists(sidecar);
                server.Slow = false;
                mgr.Shutdown();
                Check("Remove of running task cleans .lensing after worker exit without orphan sidecar",
                    removedFromList && sidecarGone && stillGone && task.State == TaskState.Cancelled,
                    $"removed={removedFromList} sideGone={sidecarGone} stillGone={stillGone} state={task.State}");
            }
            finally { server.Slow = false; mgr.Shutdown(); }
        }

        // 11) IsMergeSpaceInsufficient 纯判定
        {
            object? R(long free, long need) => InvokeStatic(typeof(DownloadEngine), "IsMergeSpaceInsufficient", free, need);
            bool ok = R(1024, 2048) is true && R(2048, 2048) is false && R(-1, 2048) is false && R(0, 0) is false && R(0, 1) is true;
            Check("IsMergeSpaceInsufficient only rejects known insufficient space",
                ok, $"ok={ok}");
        }

        // 12) 合并前磁盘空间预检：不足时保留已下分片且不写 .lensing-merge，释放空间后续传成功
        {
            var field = typeof(DownloadEngine).GetProperty("FreeSpaceProbeForTests", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            var prev = field?.GetValue(null);
            string dir = Path.Combine(root, "diskchk_" + Guid.NewGuid().ToString("N"));
            string outPath = Path.Combine(dir, "f.bin");
            int hitsBefore = server.HitsOf("/a/f.bin");
            try
            {
                field?.SetValue(null, (Func<string, long>)(_ => 1024));
                var o1 = Options("/a/f.bin", dir);
                o1.OutputPath = outPath; o1.Threads = 4; o1.ResumeOutput = true;
                var r1 = await engine.DownloadAsync(o1, null, default);
                string stateDir = outPath + ".lensing";
                long partBytes = Directory.Exists(stateDir)
                    ? Directory.GetFiles(stateDir, "part-*.bin").Sum(f => new FileInfo(f).Length) : 0;
                bool noOutputAfterR1 = !File.Exists(outPath) && !File.Exists(outPath + ".lensing-merge");
                field?.SetValue(null, null);
                var o2 = Options("/a/f.bin", dir);
                o2.OutputPath = outPath; o2.Threads = 4; o2.ResumeOutput = true;
                var r2 = await engine.DownloadAsync(o2, null, default);
                Check("Merge disk-space precheck preserves completed parts and allows resume after space freed",
                    field != null && !r1.Ok && r1.Error.Contains("磁盘剩余空间不足", StringComparison.Ordinal) &&
                    noOutputAfterR1 && partBytes == server.FileA.Length &&
                    r2.Ok && r2.Sha256 == Sha(server.FileA),
                    $"hook={field != null} r1ok={r1.Ok} partBytes={partBytes} err={r1.Error} r2ok={r2.Ok}");
            }
            finally { field?.SetValue(null, prev); }
        }

        // 13) 合并阶段上报「正在合并 x%」进度且合并哈希正确
        {
            var ticks = new List<DownloadProgress>();
            var prog = new SyncProgress(p => ticks.Add(p));
            var o = Options("/a/f.bin");
            o.ChunkKiB = 512;
            var r = await engine.DownloadAsync(o, prog, default);
            var mergeTicks = ticks.Where(t => t.Note != null && t.Note.StartsWith("正在合并", StringComparison.Ordinal)).ToList();
            Check("Merge stage reports live 'merging x%' notes and exact hash",
                r.Ok && r.Sha256 == Sha(server.FileA) && mergeTicks.Count >= 2 && mergeTicks.Last().Note.Contains("100%", StringComparison.Ordinal),
                $"mergeTicks={mergeTicks.Count} last={(mergeTicks.Count > 0 ? mergeTicks.Last().Note : "")} hashOk={r.Sha256 == Sha(server.FileA)}");
        }

        // 14) 自适应连接边际收益判定（加路提升 <12% 不再盲目加）
        {
            object? G(double cur, double prev, bool grew, int active, int maxW, int parts) =>
                InvokeStatic(typeof(DownloadEngine), "ShouldGrowAdaptiveConnections", cur, prev, grew, active, maxW, parts);
            bool ok = G(103, 100, true, 2, 8, 5) is false
                && G(120, 100, true, 2, 8, 5) is true
                && G(105, 100, false, 1, 8, 5) is true
                && G(0, 100, true, 2, 8, 5) is false
                && G(200, 100, true, 8, 8, 5) is false
                && G(200, 100, false, 2, 8, 0) is false;
            Check("ShouldGrowAdaptiveConnections requires >=12% marginal throughput gain",
                ok, $"ok={ok}");
        }

        // 15) FTP -K - 配置：密码不进 argv、引号反斜杠转义、CR/LF 剥离防配置注入
        {
            string cfg = InvokeStatic(typeof(DownloadEngine), "BuildCurlUserConfig", "bob", "p@ss\"w\\ord") as string ?? "";
            string inj = InvokeStatic(typeof(DownloadEngine), "BuildCurlUserConfig", "u", "a\nproxy = http://evil\r\n") as string ?? "";
            bool cfgOk = cfg.Contains("user = ") && cfg.Contains("p@ss\\\"w\\\\ord") &&
                        !cfg.Contains("p@ss\"w\\ord\n");
            int nlCount = inj.Count(c => c == '\n');
            int crCount = inj.Count(c => c == '\r');
            Check("BuildCurlUserConfig escapes quotes/backslashes and strips CR/LF injection",
                cfgOk && nlCount == 1 && crCount == 0 && inj.Contains("user = "),
                $"cfg={cfg.Replace("\n", "\\n")} injNl={nlCount} injCr={crCount}");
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

internal sealed class LocalH2Server : IDisposable
{
    public byte[] Data = new byte[16 * 1024 * 1024];
    public string Url = "";
    public string CertThumbprint = "";
    public double PerTcpCapBps;
    public string RequireCookie = "";
    public int ActiveTcp, PeakTcp;
    public int PartActiveTcp, PartPeakTcp;
    public int PartRangeRequests, PartIfRangeCount, MissingCookieRequests;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _partConns = new(StringComparer.Ordinal);

    private IHost? _host;
    private RSA? _rsa;
    private X509Certificate2? _cert;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ConnPacer> _pacers = new(StringComparer.Ordinal);

    private sealed class ConnPacer
    {
        private readonly object _gate = new();
        private double _tokens;
        private long _last = Stopwatch.GetTimestamp();
        public double Rate;

        public ConnPacer(double rate) { Rate = rate; _tokens = rate * 0.1; }

        public double TryTake(int n)
        {
            lock (_gate)
            {
                long now = Stopwatch.GetTimestamp();
                double dt = (now - _last) / (double)Stopwatch.Frequency;
                _last = now;
                _tokens = Math.Min(Rate * 0.25, _tokens + dt * Rate);
                if (_tokens >= n) { _tokens -= n; return 0; }
                return Math.Max(5, (n - _tokens) / Rate * 1000.0);
            }
        }
    }

    public static async Task<LocalH2Server> StartAsync()
    {
        var s = new LocalH2Server();
        new Random(2026).NextBytes(s.Data);
        var rsa = RSA.Create(2048);
        s._rsa = rsa;
        var cr = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        cr.CertificateExtensions.Add(san.Build());
        using var tmp = cr.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
        s._cert = new X509Certificate2(tmp.Export(X509ContentType.Pfx), (string?)null, X509KeyStorageFlags.DefaultKeySet);
        s.CertThumbprint = s._cert.Thumbprint;

        var host = Host.CreateDefaultBuilder()
            .ConfigureLogging(l => l.ClearProviders())
            .ConfigureWebHostDefaults(web =>
            {
                web.ConfigureKestrel(k =>
                {
                    k.Listen(IPAddress.Loopback, 0, lo =>
                    {
                        lo.Protocols = HttpProtocols.Http2;
                        lo.UseHttps(s._cert!);
                        lo.Use(next => async conn =>
                        {
                            int active = Interlocked.Increment(ref s.ActiveTcp);
                            int cur;
                            while (active > (cur = Volatile.Read(ref s.PeakTcp)) &&
                                   Interlocked.CompareExchange(ref s.PeakTcp, active, cur) != cur) { }
                            try { await next(conn); }
                            finally
                            {
                                if (s._partConns.ContainsKey(conn.ConnectionId)) Interlocked.Decrement(ref s.PartActiveTcp);
                                Interlocked.Decrement(ref s.ActiveTcp);
                            }
                        });
                    });
                });
                web.Configure(app => app.Run(async ctx =>
                {
                    string path = ctx.Request.Path;
                    if (path != "/h2big.bin") { ctx.Response.StatusCode = 404; return; }
                    if (s.RequireCookie.Length > 0 && ctx.Request.Headers.Cookie.ToString() != s.RequireCookie)
                        Interlocked.Increment(ref s.MissingCookieRequests);

                    string? range = ctx.Request.Headers.Range;
                    bool isPart = range != null && range != "bytes=0-0";
                    long a = 0, b = s.Data.Length - 1;
                    if (!string.IsNullOrWhiteSpace(range) && range.StartsWith("bytes=", StringComparison.Ordinal))
                    {
                        var bits = range[6..].Split('-');
                        a = long.Parse(bits[0]);
                        if (bits[1].Length > 0) b = Math.Min(b, long.Parse(bits[1]));
                        ctx.Response.StatusCode = 206;
                        ctx.Response.Headers.ContentRange = $"bytes {a}-{b}/{s.Data.Length}";
                    }
                    else ctx.Response.StatusCode = 200;

                    if (isPart)
                    {
                        string cid = ctx.Connection.Id;
                        if (s._partConns.TryAdd(cid, 0))
                        {
                            int pa = Interlocked.Increment(ref s.PartActiveTcp);
                            int cp;
                            while (pa > (cp = Volatile.Read(ref s.PartPeakTcp)) &&
                                   Interlocked.CompareExchange(ref s.PartPeakTcp, pa, cp) != cp) { }
                        }
                        Interlocked.Increment(ref s.PartRangeRequests);
                        if (ctx.Request.Headers.ContainsKey("If-Range")) Interlocked.Increment(ref s.PartIfRangeCount);
                    }
                    ctx.Response.Headers.ETag = "\"h2fixed1\"";
                    int len = (int)(b - a + 1);
                    ctx.Response.ContentLength = len;
                    int pos = (int)a, rem = len;
                    var ct = ctx.RequestAborted;
                    while (rem > 0)
                    {
                        int n = Math.Min(32768, rem);
                        double cap = s.PerTcpCapBps;
                        if (cap > 0)
                        {
                            var pacer = s._pacers.GetOrAdd(ctx.Connection.Id, _ => new ConnPacer(cap));
                            pacer.Rate = cap;
                            while (true)
                            {
                                double w = pacer.TryTake(n);
                                if (w <= 0) break;
                                await Task.Delay(TimeSpan.FromMilliseconds(w), ct);
                            }
                        }
                        await ctx.Response.Body.WriteAsync(s.Data.AsMemory(pos, n), ct);
                        pos += n;
                        rem -= n;
                    }
                }));
            }).Build();
        s._host = host;
        await host.StartAsync();
        string addr = host.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()
            .Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()!.Addresses.First();
        s.Url = addr.Replace("localhost", "127.0.0.1");
        return s;
    }

    public void ResetRequestStats()
    {
        Interlocked.Exchange(ref PartRangeRequests, 0);
        Interlocked.Exchange(ref PartIfRangeCount, 0);
        Interlocked.Exchange(ref MissingCookieRequests, 0);
    }

    public async Task ResetAsync()
    {
        await Task.Delay(450);
        Interlocked.Exchange(ref PeakTcp, Volatile.Read(ref ActiveTcp));
        Interlocked.Exchange(ref PartPeakTcp, Volatile.Read(ref PartActiveTcp));
        ResetRequestStats();
    }

    public void Dispose()
    {
        try { _host?.StopAsync().GetAwaiter().GetResult(); } catch { }
        try { _host?.Dispose(); } catch { }
        try { _cert?.Dispose(); } catch { }
        try { _rsa?.Dispose(); } catch { }
    }
}
