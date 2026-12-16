using System.Net;
using System.Text;

namespace Lensing.App;

/// <summary>本地测试服务器：Range、限速、空响应、ETag 与 HLS 播放列表。</summary>
internal sealed class TestServer
{
    public readonly byte[] FileA = Blob(3_000_000, 1);
    public readonly byte[] FileB = Blob(3_000_000, 2);
    public readonly byte[] Video = Blob(400_000, 3);
    public readonly byte[][] Segments = Enumerable.Range(0, 8).Select(i => Blob(120_000, 20 + i)).ToArray();

    public volatile bool Slow;
    public int EmptyHits;
    public int SegmentHits;
    public string Url { get; }

    private readonly HttpListener _listener = new();

    public TestServer(int port)
    {
        // Windows 上非管理员只能直接监听 localhost 前缀。
        Url = "http://localhost:" + port;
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

    private async Task ServeAsync(HttpListenerContext context)
    {
        var response = context.Response;
        try
        {
            string path = context.Request.Url!.AbsolutePath;
            string? range = context.Request.Headers["Range"];
            bool probe = range == "bytes=0-0";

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
