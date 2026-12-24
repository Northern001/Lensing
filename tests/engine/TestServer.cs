using System.Net;
using System.Text;

namespace Lensing.App;

/// <summary>本地测试服务器：Range、限速、空响应、ETag、中途换文件/限流/403 故障注入与 HLS 播放列表。</summary>
internal sealed class TestServer
{
    public readonly byte[] FileA = Blob(3_000_000, 1);
    public readonly byte[] FileB = Blob(3_000_000, 2);
    public readonly byte[] Video = Blob(400_000, 3);
    public readonly byte[][] Segments = Enumerable.Range(0, 8).Select(i => Blob(120_000, 20 + i)).ToArray();
    public readonly byte[] StealData = Blob(4 * 1024 * 1024, 77);
    public const int WdSize = 2 * 1024 * 1024;
    public const int BusySize = 512 * 1024;

    public volatile bool Slow;
    public int EmptyHits;
    public int SegmentHits;
    public int Always500Hits;
    public int TrickleHits;
    public int WdRequests;
    public long WdFirstStreamBytes;
    public string? RedirectTarget;
    public int OriginRedirectHits;
    public int DestFileHits;
    public int WholeGetHits;
    public bool WholeCutEvery;
    public readonly System.Collections.Concurrent.ConcurrentBag<string?> DestCookies = new();
    public readonly System.Collections.Concurrent.ConcurrentBag<string?> DestAuths = new();
    public string Url { get; }

    // 1.8.9 DASH/HLS 自定义夹具与故障注入：Files 提供按路径的字节内容（支持 Range 206），Rules 提供故障/慢流规则。
    public sealed class FaultRule
    {
        public int FailFirst;          // 前 N 次请求返回 Status 失败（int.MaxValue = 一直失败）
        public int Status = 500;
        public int RetryAfterSec;      // >0 时响应带 Retry-After 头
        public bool IgnoreRange;       // 忽略 Range 头一律回 200 整文件
        public int DelayMsPerChunk;    // >0 时按固定小块与间隔发送（模拟持续有数据的慢流）
        public int ChunkBytes = 16384;
    }

    public readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> Files = new(StringComparer.Ordinal);
    public readonly System.Collections.Concurrent.ConcurrentDictionary<string, FaultRule> Rules = new(StringComparer.Ordinal);
    public readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> PathHits = new(StringComparer.Ordinal);
    public readonly System.Collections.Concurrent.ConcurrentBag<string> FullGetPaths = new();
    public readonly System.Collections.Concurrent.ConcurrentBag<string> RecordedRanges = new();
    public readonly System.Collections.Concurrent.ConcurrentQueue<string> RequestLog = new();
    public readonly System.Collections.Concurrent.ConcurrentBag<string> RawUrls = new();

    public int HitsOf(string path) => PathHits.TryGetValue(path, out int h) ? h : 0;

    private async Task<bool> TryCustomAsync(HttpListenerContext context, string path, string? range)
    {
        bool inFiles = Files.TryGetValue(path, out byte[]? data);
        bool hasRule = Rules.TryGetValue(path, out var rule);
        if (!inFiles && !hasRule) return false;

        var response = context.Response;
        int hit = PathHits.AddOrUpdate(path, 1, (_, c) => c + 1);
        RequestLog.Enqueue(path);
        RawUrls.Add(context.Request.Url!.PathAndQuery);
        if (range == null) FullGetPaths.Add(path);
        else RecordedRanges.Add(path + " " + range);

        if (hasRule && rule != null)
        {
            if (rule.FailFirst > 0 && hit <= rule.FailFirst)
            {
                response.StatusCode = rule.Status;
                if (rule.RetryAfterSec > 0)
                    response.Headers["Retry-After"] = rule.RetryAfterSec.ToString(System.Globalization.CultureInfo.InvariantCulture);
                response.ContentLength64 = 0;
                response.Close();
                return true;
            }
            if (rule.IgnoreRange) range = null;
        }

        if (data == null)
        {
            response.StatusCode = 404;
            response.ContentLength64 = 0;
            response.Close();
            return true;
        }

        int start = 0, end = data.Length - 1;
        bool isRange = false;
        if (range != null && range.StartsWith("bytes=", StringComparison.Ordinal))
        {
            var bits = range[6..].Split('-');
            start = int.Parse(bits[0]);
            if (bits[1].Length > 0) end = Math.Min(end, int.Parse(bits[1]));
            isRange = start <= end;
        }
        if (!isRange) { start = 0; end = data.Length - 1; }

        response.StatusCode = isRange ? 206 : 200;
        if (isRange) response.Headers["Content-Range"] = $"bytes {start}-{end}/{data.Length}";
        response.ContentLength64 = end - start + 1;

        int chunkSize = hasRule && rule != null && rule.ChunkBytes > 0 ? rule.ChunkBytes : 16384;
        int delayMs = hasRule && rule != null ? rule.DelayMsPerChunk : 0;
        while (start <= end)
        {
            int n = Math.Min(chunkSize, end + 1 - start);
            response.OutputStream.Write(data, start, n);
            start += n;
            if (delayMs > 0) await Task.Delay(delayMs);
        }
        response.Close();
        return true;
    }

    private int _busyInflight;
    private readonly HttpListener _listener = new();

    public TestServer(int port, string host = "localhost")
    {
        // Windows 上非管理员只能直接监听 localhost / 127.0.0.1 前缀。
        Url = "http://" + host + ":" + port;
        _listener.Prefixes.Add(Url + "/");
        _listener.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                var context = await _listener.GetContextAsync();
                _ = Task.Run(() => ServeAsync(context));
            }
        });
    }

    private static byte[] Blob(int size, int seed)
    {
        var data = new byte[size];
        new Random(seed).NextBytes(data);
        return data;
    }

    private static void WriteRange(HttpListenerResponse response, byte[] data, int start, int end, string etag = "")
    {
        response.StatusCode = 206;
        response.Headers["Content-Range"] = $"bytes {start}-{end}/{data.Length}";
        response.ContentLength64 = end - start + 1;
        if (etag.Length > 0) response.Headers["ETag"] = etag;
        response.OutputStream.Write(data, start, end - start + 1);
        response.Close();
    }

    private static void WriteFull(HttpListenerResponse response, byte[] data, string etag = "")
    {
        response.StatusCode = 200;
        response.ContentLength64 = data.Length;
        if (etag.Length > 0) response.Headers["ETag"] = etag;
        response.OutputStream.Write(data, 0, data.Length);
        response.Close();
    }

    private async Task<bool> TrySpecialAsync(HttpListenerContext context, string path, string? range, bool probe)
    {
        var response = context.Response;

        if (path == "/redir_cross")
        {
            Interlocked.Increment(ref OriginRedirectHits);
            response.StatusCode = 302;
            if (RedirectTarget != null) response.RedirectLocation = RedirectTarget;
            response.ContentLength64 = 0;
            response.Close();
            return true;
        }

        if (path == "/dest_redir.bin")
        {
            DestCookies.Add(context.Request.Headers["Cookie"]);
            DestAuths.Add(context.Request.Headers["Authorization"]);
            Interlocked.Increment(ref DestFileHits);
            int s = 0, e = probe ? 0 : FileA.Length - 1;
            if (range != null)
            {
                var bits = range["bytes=".Length..].Split('-');
                s = int.Parse(bits[0]);
                e = bits[1].Length > 0 ? Math.Min(int.Parse(bits[1]), FileA.Length - 1) : FileA.Length - 1;
            }
            if (range == null) WriteFull(response, FileA, "\"redir-dest\"");
            else WriteRange(response, FileA, s, e, "\"redir-dest\"");
            return true;
        }

        if (path == "/flaky_whole.bin")
        {
            if (probe)
            {
                // Non-Range probe: plain 200 with Content-Length, no Content-Range.
                WriteFull(response, FileA);
                return true;
            }
            int h = Interlocked.Increment(ref WholeGetHits);
            if (WholeCutEvery || h == 1)
            {
                response.StatusCode = 200;
                response.ContentLength64 = FileA.Length;
                response.KeepAlive = false;
                response.OutputStream.Write(FileA, 0, 120 * 1024);
                response.OutputStream.Flush();
                response.Abort();
            }
            else
            {
                WriteFull(response, FileA);
            }
            return true;
        }

        if (path == "/whole_429.bin")
        {
            if (probe)
            {
                WriteFull(response, FileA);
                return true;
            }
            int h = Interlocked.Increment(ref WholeGetHits);
            if (h == 1)
            {
                response.StatusCode = 429;
                response.Headers["Retry-After"] = "1";
                response.ContentLength64 = 0;
                response.Close();
            }
            else
            {
                WriteFull(response, FileA);
            }
            return true;
        }

        // 首字节区间连接慢（~64 KiB/s 连续发送），其余起点偏移的请求快：空闲连接若能窃取慢片后半段就能大幅提速。
        if (path == "/steal/f.bin")
        {
            int s = 0, e = probe ? 0 : StealData.Length - 1;
            if (range != null)
            {
                var bits = range["bytes=".Length..].Split('-');
                s = int.Parse(bits[0]);
                e = bits[1].Length > 0 ? Math.Min(int.Parse(bits[1]), StealData.Length - 1) : StealData.Length - 1;
            }
            bool slowLane = !probe && s == 0;
            response.StatusCode = 206;
            response.Headers["Content-Range"] = $"bytes {s}-{e}/{StealData.Length}";
            response.Headers["ETag"] = "\"steal-v1\"";
            response.ContentLength64 = e - s + 1;
            response.KeepAlive = false;
            try
            {
                int pos = s;
                if (slowLane)
                {
                    while (pos <= e)
                    {
                        int n = Math.Min(4096, e + 1 - pos);
                        response.OutputStream.Write(StealData, pos, n);
                        await response.OutputStream.FlushAsync();
                        pos += n;
                        await Task.Delay(62);
                    }
                }
                else
                {
                    while (pos <= e)
                    {
                        int n = Math.Min(65536, e + 1 - pos);
                        response.OutputStream.Write(StealData, pos, n);
                        pos += n;
                    }
                }
                response.Close();
            }
            catch
            {
                // 原 worker 在区间被收缩后提前结束读取并关闭连接，属正常现象。
            }
            return true;
        }

        // 慢连接看门狗测试：文件总长 2 MiB，第一条数据连接限速在 ~16 KiB/s 滴流（永不空闲但极慢），
        // 断线后从偏移处重连的新连接（第 2 条及以后非探测请求）全速发送。
        if (path == "/wd_slow/f.bin")
        {
            if (probe)
            {
                response.StatusCode = 206;
                response.Headers["Content-Range"] = $"bytes 0-0/{WdSize}";
                response.Headers["ETag"] = "\"wd-v1\"";
                response.ContentLength64 = 1;
                response.OutputStream.Write(StealData, 0, 1);
                response.Close();
                return true;
            }
            int reqNo = Interlocked.Increment(ref WdRequests);
            var bits = range!.Trim()["bytes=".Length..].Split('-');
            int s = int.Parse(bits[0]);
            int e = bits[1].Length > 0 ? Math.Min(int.Parse(bits[1]), WdSize - 1) : WdSize - 1;
            response.StatusCode = 206;
            response.Headers["Content-Range"] = $"bytes {s}-{e}/{WdSize}";
            response.Headers["ETag"] = "\"wd-v1\"";
            response.ContentLength64 = e - s + 1;
            response.KeepAlive = false;
            try
            {
                int pos = s;
                if (reqNo == 1)
                {
                    while (pos <= e)
                    {
                        int n = Math.Min(1024, e + 1 - pos);
                        response.OutputStream.Write(StealData, pos, n);
                        await response.OutputStream.FlushAsync();
                        Interlocked.Add(ref WdFirstStreamBytes, n);
                        pos += n;
                        await Task.Delay(62);
                    }
                }
                else
                {
                    while (pos <= e)
                    {
                        int n = Math.Min(65536, e + 1 - pos);
                        response.OutputStream.Write(StealData, pos, n);
                        pos += n;
                    }
                }
                response.Close();
            }
            catch
            {
                // 被看门狗主动取消的流，对端断开写入失败属预期。
            }
            return true;
        }

        // 中途换同尺寸文件且服务端在 206 上返回新 ETag（忽略 If-Range 的坏 CDN）：
        // start < 512 KiB 恒给 FileA，其余范围恒给 FileB，按偏移确定性制造“不拦截就必拼坏”的场景。
        if (path == "/swap206/f.bin")
        {
            int s = 0, e = probe ? 0 : 2_999_999;
            if (range != null)
            {
                var bits = range["bytes=".Length..].Split('-');
                s = int.Parse(bits[0]);
                e = bits[1].Length > 0 ? Math.Min(int.Parse(bits[1]), 2_999_999) : 2_999_999;
            }
            bool fromA = e < 524288;
            WriteRange(response, fromA ? FileA : FileB, s, e, fromA ? "\"swap-a\"" : "\"swap-b\"");
            return true;
        }

        // 探测节点缓存了旧 ETag "v1"，分片请求若带 If-Range: "v1" 服务端按规范回 200 全文（当前版本为 "v2"）。
        if (path == "/swap200/f.bin")
        {
            if (probe)
            {
                WriteRange(response, FileA, 0, 0, "\"v1\"");
            }
            else
            {
                string? ir = context.Request.Headers["If-Range"];
                if (ir != "\"v2\"")
                {
                    WriteFull(response, FileB, "\"v2\"");
                }
                else
                {
                    var bits = (range ?? "bytes=0-").Trim()["bytes=".Length..].Split('-');
                    int s = int.Parse(bits[0]);
                    int e = bits[1].Length > 0 ? Math.Min(int.Parse(bits[1]), FileB.Length - 1) : FileB.Length - 1;
                    WriteRange(response, FileB, s, e, "\"v2\"");
                }
            }
            return true;
        }

        if (path == "/always500/f.bin")
        {
            if (probe) { WriteRange(response, FileA, 0, 0); return true; }
            Interlocked.Increment(ref Always500Hits);
            response.StatusCode = 500;
            response.ContentLength64 = 0;
            response.Close();
            return true;
        }

        // 每次发 4 KiB 就断流：旧逻辑把“有进展”当无限重试理由，修复后应按无实质进展消耗重试额度。
        if (path == "/trickle/f.bin")
        {
            if (probe) { WriteRange(response, FileA, 0, 0); return true; }
            Interlocked.Increment(ref TrickleHits);
            int s = int.Parse(range!["bytes=".Length..].Split('-')[0]);
            int e = range.Split('-')[1] is { Length: > 0 } b ? Math.Min(int.Parse(b), FileA.Length - 1) : FileA.Length - 1;
            response.StatusCode = 206;
            response.Headers["Content-Range"] = $"bytes {s}-{e}/{FileA.Length}";
            response.ContentLength64 = e - s + 1;
            response.OutputStream.Write(FileA, s, Math.Min(4096, e - s + 1));
            response.Close();
            return true;
        }

        // 限并发服务器：非探测请求同时超过 2 个就回 503；放行的按约 128 KiB/s 连续发送。
        if (path == "/busy/f.bin")
        {
            if (probe)
            {
                response.StatusCode = 206;
                response.Headers["Content-Range"] = $"bytes 0-0/{BusySize}";
                response.Headers["ETag"] = "\"busy\"";
                response.ContentLength64 = 1;
                response.OutputStream.Write(FileA, 0, 1);
                response.Close();
                return true;
            }
            int cur = Interlocked.Increment(ref _busyInflight);
            try
            {
                if (cur > 2)
                {
                    response.StatusCode = 503;
                    response.ContentLength64 = 0;
                    response.Close();
                    return true;
                }
                var bits = range!.Trim()["bytes=".Length..].Split('-');
                int s = int.Parse(bits[0]);
                int e = bits[1].Length > 0 ? Math.Min(int.Parse(bits[1]), BusySize - 1) : BusySize - 1;
                response.StatusCode = 206;
                response.Headers["Content-Range"] = $"bytes {s}-{e}/{BusySize}";
                response.Headers["ETag"] = "\"busy\"";
                response.ContentLength64 = e - s + 1;
                response.SendChunked = false;
                response.KeepAlive = false;
                int pos = s;
                while (pos <= e)
                {
                    int n = Math.Min(8192, e + 1 - pos);
                    response.OutputStream.Write(FileA, pos, n);
                    await response.OutputStream.FlushAsync();
                    pos += n;
                    await Task.Delay(250);
                }
                response.Close();
            }
            finally
            {
                Interlocked.Decrement(ref _busyInflight);
            }
            return true;
        }

        // 过期的网盘直链：探测与带 fresh=1 的请求正常返回，其它非探测 Range 请求回 403。
        if (path == "/cloudfile_dl/data.bin")
        {
            bool fresh = context.Request.Url!.Query.Contains("fresh=1", StringComparison.Ordinal);
            if (!fresh && !probe)
            {
                response.StatusCode = 403;
                response.ContentLength64 = 0;
                response.Close();
                return true;
            }
            if (range == null)
            {
                WriteFull(response, FileA, "\"cf1\"");
            }
            else
            {
                var bits = range["bytes=".Length..].Split('-');
                int s = int.Parse(bits[0]);
                int e = bits[1].Length > 0 ? Math.Min(int.Parse(bits[1]), FileA.Length - 1) : FileA.Length - 1;
                WriteRange(response, FileA, s, e, "\"cf1\"");
            }
            return true;
        }

        return false;
    }

    private async Task ServeAsync(HttpListenerContext context)
    {
        var response = context.Response;
        try
        {
            string path = context.Request.Url!.AbsolutePath;
            string? range = context.Request.Headers["Range"];
            bool probe = range == "bytes=0-0";

            if (await TrySpecialAsync(context, path, range, probe)) return;
            if (await TryCustomAsync(context, path, range)) return;

            if (path == "/empty.bin" && !probe)
            {
                Interlocked.Increment(ref EmptyHits);
                response.StatusCode = 206;
                response.SendChunked = true;
                response.Close();
                return;
            }
            if (path == "/audio.m4s" && !probe)
            {
                response.StatusCode = 503;
                response.Close();
                return;
            }
            if (path.EndsWith(".m3u8", StringComparison.Ordinal))
            {
                response.OutputStream.Write(Encoding.UTF8.GetBytes(Playlist(path)));
                response.Close();
                return;
            }

            bool segment = path.StartsWith("/seg", StringComparison.Ordinal);
            byte[]? data = path switch
            {
                "/a/f.bin" or "/empty.bin" or "/signed1/f.bin" or "/signed2/f.bin" => FileA,
                "/large/f.bin" => StealData,
                "/b/f.bin" => FileB,
                "/video.m4s" or "/mirror.m4s" or "/audio.m4s" => Video,
                _ => segment ? Segments[path[4] - '0'] : null
            };
            if (data == null)
            {
                response.StatusCode = 404;
                response.Close();
                return;
            }
            if (segment)
            {
                Interlocked.Increment(ref SegmentHits);
                if (Slow && path[4] >= '4') await Task.Delay(3000); // 后一半切片慢，用来测暂停后续传
            }
            if (path.StartsWith("/signed", StringComparison.Ordinal)) response.Headers["ETag"] = "\"same\"";

            int start = 0, end = data.Length - 1;
            if (range != null)
            {
                var bits = range["bytes=".Length..].Split('-');
                start = int.Parse(bits[0]);
                if (bits[1].Length > 0) end = Math.Min(end, int.Parse(bits[1]));
                response.StatusCode = 206;
                response.Headers["Content-Range"] = $"bytes {start}-{end}/{data.Length}";
            }
            response.ContentLength64 = end - start + 1;
            while (start <= end)
            {
                int n = Math.Min(16384, end + 1 - start);
                response.OutputStream.Write(data, start, n);
                start += n;
                if (Slow && !segment) await Task.Delay(20);
            }
            response.Close();
        }
        catch
        {
            // 测试会主动断开连接
            try { response.Abort(); } catch { }
        }
    }

    private static string Playlist(string path)
    {
        if (path == "/master.m3u8")
            return "#EXTM3U\n" +
                   "#EXT-X-STREAM-INF:AVERAGE-BANDWIDTH=900,BANDWIDTH=1000\nlow.m3u8\n" +
                   "#EXT-X-STREAM-INF:AVERAGE-BANDWIDTH=100,BANDWIDTH=5000\nlist.m3u8\n";

        var text = new StringBuilder("#EXTM3U\n");
        if (path == "/sample.m3u8") text.Append("#EXT-X-KEY:METHOD=SAMPLE-AES,URI=\"key\"\n");
        for (int i = 0; i < 8; i++)
        {
            string name = path == "/bad.m3u8" && i == 0 ? "missing" : "seg" + i;
            // 每次给不同的签名参数，模拟会过期的播放列表
            text.Append("#EXTINF:1,\n").Append(name).Append(".ts?sig=").Append(Guid.NewGuid()).Append('\n');
        }
        return text.Append("#EXT-X-ENDLIST\n").ToString();
    }
}
