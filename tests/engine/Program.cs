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

    // ---- 本地 API 的调用方校验 ----
    using var api = new ApiServer(new DownloadManager());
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
