using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace Lensing.App;

public sealed partial class DownloadEngine
{
    private sealed class HlsSegment
    {
        public string Url = "";
        public string KeyUri = "";
        public string IvHex = "";
        public long Sequence;
        public long ByteOffset = -1;
        public long ByteLength;
    }

    private async Task<DownloadResult> DownloadHlsAsync(DownloadOptions o, string dir,
        IProgress<DownloadProgress>? progress, CancellationToken ct, Stopwatch sw)
    {
        using var client = CreateClient(o, Math.Clamp(o.Threads, DownloadLimits.MinThreads, DownloadLimits.MaxThreads) + 2);
        string playlistUrl = o.Url;
        string text;
        (text, playlistUrl) = await FetchTextAsync(client, o, playlistUrl, ct);

        // Master playlist: pick the highest-bandwidth variant.
        for (int depth = 0; depth < 3; depth++)
        {
            var variants = ParseVariants(text, playlistUrl);
            if (variants.Count == 0) break;
            var best = variants.OrderByDescending(v => v.Bandwidth).First();
            (text, playlistUrl) = await FetchTextAsync(client, o, best.Url, ct);
        }

        var segments = ParseMedia(text, playlistUrl, out string mapUri, out bool isFmp4,
            out bool hasEnd, out long mapOffset, out long mapLength);
        if (segments.Count == 0)
            return Fail("播放列表里没有可下载的切片", 0, 6);

        string suggested = "";
        try
        {
            suggested = Uri.UnescapeDataString(Path.GetFileName(new Uri(playlistUrl).AbsolutePath));
            if (suggested.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
                suggested = suggested.Substring(0, suggested.Length - 5);
        }
        catch { }
        suggested = CleanFileName(suggested);
        if (suggested.Length == 0) suggested = "video";

        string output = ChooseHlsOutput(o, dir, suggested, isFmp4);
        string writeOutput = output;
        bool remuxToRequested = false;
        if (!isFmp4 && o.AutoFinalizeMedia && output.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
        {
            // 显式要 .mp4：先按 MPEG-TS 写到 <输出>.source.ts，返回前由 FinalizeMediaAsync 无损换封装为 .mp4。
            writeOutput = output + ".source.ts";
            remuxToRequested = true;
        }
        try
        {
            var result = await DownloadHlsSegmentsAsync(o, client, segments, mapUri, mapOffset, mapLength,
                hasEnd, writeOutput, progress, ct, sw);
            if (remuxToRequested && result.Ok) result.FinalizeTarget = output;
            return result;
        }
        finally
        {
            ReleaseOutput(output);
        }
    }

    /// <summary>切片清单指纹：只看路径、范围与密钥路径，签名参数每次刷新都变，不参与比较。</summary>
    private static string HlsFingerprint(List<HlsSegment> segments, string mapUri, long mapOffset)
    {
        static string PathOf(string url) => url.Length > 0 ? new Uri(url).AbsolutePath : "";
        var sb = new StringBuilder();
        sb.Append(PathOf(mapUri)).Append('|').Append(mapOffset).Append('\n');
        foreach (var s in segments)
            sb.Append(PathOf(s.Url)).Append('|').Append(s.ByteOffset).Append('|').Append(s.ByteLength)
                .Append('|').Append(s.Sequence).Append('|').Append(PathOf(s.KeyUri))
                .Append('|').Append(s.IvHex).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private async Task<DownloadResult> DownloadHlsSegmentsAsync(DownloadOptions o, HttpClient client,
        List<HlsSegment> segments, string mapUri, long mapOffset, long mapLength, bool hasEnd,
        string output, IProgress<DownloadProgress>? progress, CancellationToken ct, Stopwatch sw)
    {
        // 暂停/失败后保留已完成的切片；播放列表内容没变就接着下。
        string tempDir = output + ".lensing-hls";
        string indexFile = Path.Combine(tempDir, "index.txt");
        string fingerprint = HlsFingerprint(segments, mapUri, mapOffset);
        string? oldIndex = null;
        if (File.Exists(indexFile))
        {
            try { oldIndex = File.ReadAllText(indexFile); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { oldIndex = null; }
        }
        bool resume = !o.Force && o.ResumeOutput && oldIndex != null && oldIndex == fingerprint;
        if (!resume)
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            Directory.CreateDirectory(tempDir);
            File.WriteAllText(indexFile, fingerprint);
        }
        try { foreach (var tmp in Directory.GetFiles(tempDir, "*.tmp")) TryDeleteQuiet(tmp); } catch { }

        long bytes = 0;
        long segDoneBytes = 0;
        int completed = 0;
        var keyCache = new ConcurrentDictionary<string, byte[]>(StringComparer.Ordinal);
        using var keySem = new SemaphoreSlim(1, 1);
        var limiter = new RateLimiter(o.LimitBytesPerSec);
        var pump = new ProgressPump(progress, () => Interlocked.Read(ref bytes),
            () =>
            {
                int c = Interlocked.CompareExchange(ref completed, 0, 0);
                return c > 0 && segments.Count > 0
                    ? (long)(Interlocked.Read(ref segDoneBytes) / (double)c * segments.Count)
                    : 0;
            },
            () => segments.Count > 0 ? Interlocked.CompareExchange(ref completed, 0, 0) / (double)segments.Count : null,
            output);
        progress?.Report(new DownloadProgress { Done = 0, Total = 0, Fraction = 0, OutputPath = output });

        try
        {
            if (!string.IsNullOrEmpty(mapUri))
            {
                string initPath = Path.Combine(tempDir, "init.bin");
                byte[] init = mapLength > 0
                    ? await FetchBytesAsync(client, o, mapUri, ct, mapOffset >= 0 ? mapOffset : 0,
                        (mapOffset >= 0 ? mapOffset : 0) + mapLength - 1, limiter)
                    : await FetchBytesAsync(client, o, mapUri, ct, limiter: limiter);
                await File.WriteAllBytesAsync(initPath, init, ct);
                Interlocked.Add(ref bytes, init.Length);
            }

            int maxAttempts = Math.Max(0, o.Retries) + 1;
            int workers = Math.Max(1, Math.Min(Math.Clamp(o.Threads, DownloadLimits.MinThreads, DownloadLimits.MaxThreads), segments.Count));
            var workQ = new ConcurrentQueue<int>(Enumerable.Range(0, segments.Count));
            var attemptsUsed = new int[segments.Count];
            var tasks = new List<Task>();
            int requeuedCount = 0;
            Exception? failure = null;
            using var workCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            for (int w = 0; w < workers; w++)
            {
                tasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        while (!workCts.IsCancellationRequested && workQ.TryDequeue(out int i))
                        {
                            string file = Path.Combine(tempDir, "seg-" + i.ToString("00000", CultureInfo.InvariantCulture) + ".bin");
                            try
                            {
                                var seg = segments[i];
                                var existing = new FileInfo(file);
                                long expectedPlain = string.IsNullOrEmpty(seg.KeyUri) ? seg.ByteLength : -1;
                                bool canReuse = existing.Exists && existing.Length > 0 &&
                                                (expectedPlain <= 0 || existing.Length == expectedPlain);
                                long length;
                                if (canReuse)
                                {
                                    length = existing.Length;
                                    Interlocked.Add(ref bytes, length);
                                }
                                else
                                {
                                    if (existing.Exists) TryDeleteQuiet(file);
                                    attemptsUsed[i]++;
                                    length = await FetchHlsSegmentToFileOnceAsync(client, o, seg, keyCache, keySem,
                                        limiter, file, workCts.Token, n => Interlocked.Add(ref bytes, n));
                                }
                                Interlocked.Add(ref segDoneBytes, length);
                                Interlocked.Increment(ref completed);
                            }
                            catch (OperationCanceledException) when (workCts.IsCancellationRequested)
                            {
                                throw;
                            }
                            catch (Exception segEx) when (segEx is FatalHttpException or DiskWriteException or
                                System.Security.Cryptography.CryptographicException)
                            {
                                Interlocked.CompareExchange(ref failure, segEx, null);
                                workCts.Cancel();
                                break;
                            }
                            catch (Exception segEx) when (!workCts.IsCancellationRequested)
                            {
                                if (attemptsUsed[i] >= maxAttempts)
                                {
                                    Interlocked.CompareExchange(ref failure, segEx, null);
                                    workCts.Cancel();
                                    break;
                                }
                                int delayMs = SegmentRetryDelayMs(segEx, attemptsUsed[i]);
                                await Task.Delay(delayMs, workCts.Token);
                                Interlocked.Increment(ref requeuedCount);
                                workQ.Enqueue(i);
                            }
                        }
                    }
                    catch (OperationCanceledException) when (workCts.IsCancellationRequested)
                    {
                        // 用户取消，或某个分片遇到不可重试错误后主动取消
                    }
                    catch (Exception ex)
                    {
                        Interlocked.CompareExchange(ref failure, ex, null);
                        workCts.Cancel();
                    }
                }));
            }
            await Task.WhenAll(tasks);
            ct.ThrowIfCancellationRequested();
            if (failure != null) throw failure;
            if (requeuedCount > 0)
                Note(o, "HLS: deferred retry pass (" + requeuedCount + " requeued attempt(s))");

            string tempOut = output + ".lensing-merge";
            string sha;
            await using (var outFs = new FileStream(tempOut, FileMode.Create, FileAccess.Write, FileShare.None,
                             1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                using var sha256 = SHA256.Create();
                var buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
                try
                {
                    if (!string.IsNullOrEmpty(mapUri))
                        await CopyHashedAsync(Path.Combine(tempDir, "init.bin"), outFs, sha256, buffer, ct);
                    for (int i = 0; i < segments.Count; i++)
                    {
                        string file = Path.Combine(tempDir, "seg-" + i.ToString("00000", CultureInfo.InvariantCulture) + ".bin");
                        await CopyHashedAsync(file, outFs, sha256, buffer, ct);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
                await outFs.FlushAsync(ct);
                sha256.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                sha = sha256.Hash != null ? Convert.ToHexString(sha256.Hash).ToLowerInvariant() : "";
            }
            File.Move(tempOut, output, true);
            long size = new FileInfo(output).Length;
            try { Directory.Delete(tempDir, true); } catch { }
            pump.Dispose();
            progress?.Report(new DownloadProgress { Done = size, Total = size, Fraction = 1, OutputPath = output });
            if (resume) Note(o, "HLS: " + segments.Count + " segments, resumed from segment cache");
            else Note(o, "HLS: " + segments.Count + " segments");

            return new DownloadResult
            {
                Ok = true, ExitCode = 0, OutputPath = output, Size = size, Sha256 = sha,
                Seconds = sw.Elapsed.TotalSeconds,
                Note = hasEnd ? "" : "直播播放列表：已保存当前可见的 " + segments.Count + " 个切片"
            };
        }
        finally
        {
            try { File.Delete(output + ".lensing-merge"); } catch { }
            pump.Dispose();
        }
    }

    private static string ChooseHlsOutput(DownloadOptions o, string dir, string suggested, bool isFmp4)
    {
        string ext = isFmp4 ? ".mp4" : ".ts";
        if (!string.IsNullOrWhiteSpace(o.OutputPath))
        {
            string requested = o.OutputPath.Trim();
            string full = Path.IsPathRooted(requested)
                ? requested
                : Path.Combine(dir, Path.GetFileName(requested));
            string parent = Path.GetDirectoryName(full) ?? dir;
            if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
            string name = CleanFileName(Path.GetFileName(full));
            if (name.Length == 0) name = suggested + ext;
            if (Path.GetExtension(name).Length == 0) name += ext;
            return ReserveOutput(Path.Combine(parent, name), o, ".lensing-hls");
        }
        return ReserveOutput(Path.Combine(dir, suggested + ext), o, ".lensing-hls");
    }

    private async Task<(string Text, string FinalUrl)> FetchTextAsync(HttpClient client,
        DownloadOptions o, string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(url));
        ApplyHeaders(req, o);
        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var resp = await StallAsync(watchdog, ct,
            t => client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, t), "连接超时");
        resp.EnsureSuccessStatusCode();
        string text = await StallAsync(watchdog, ct, t => resp.Content.ReadAsStringAsync(t), "读取超时");
        return (text, resp.RequestMessage?.RequestUri?.ToString() ?? url);
    }

    private static async Task<byte[]> FetchBytesAsync(HttpClient client, DownloadOptions o, string url,
        CancellationToken ct, long from = -1, long to = -1, RateLimiter? limiter = null)
    {
        using var ms = new MemoryStream();
        await StreamSegmentCoreAsync(client, o, url, from, to, limiter, ms, ct, null);
        return ms.ToArray();
    }

    /// <summary>分片 HTTP 响应统一策略：429/503 带 Retry-After 可重试；4xx（除 408）与 Range 协议不符快失败。</summary>
    private static void ValidateSegmentResponse(HttpResponseMessage resp, long from, long to)
    {
        int status = (int)resp.StatusCode;
        if (status == 429 || status == 503)
            throw new RetryAfterException("HTTP " + status + " " + resp.ReasonPhrase, ParseRetryAfter(resp));
        if (status >= 400 && status < 500 && status != 408)
            throw new FatalHttpException("HTTP " + status + " " + resp.ReasonPhrase);
        resp.EnsureSuccessStatusCode();

        if (from >= 0 && to >= from)
        {
            long expected = to - from + 1;
            var cr = resp.Content.Headers.ContentRange;
            if (status == 206)
            {
                if (cr != null && cr.From is long f0 && f0 != from)
                    throw new FatalHttpException("Content-Range start mismatch (expected " + from + ")");
                if (cr != null && cr.To is long t0 && t0 != to)
                    throw new FatalHttpException("Content-Range end mismatch (expected " + to + ")");
            }
            else if (!(cr != null && cr.From == from && cr.To == to))
            {
                throw new FatalHttpException("expected 206 for range " + from + "-" + to + ", got HTTP " + status);
            }
            if (resp.Content.Headers.ContentLength is long cl && cl != expected)
                throw new FatalHttpException("segment Content-Length mismatch for range");
        }
    }

    /// <summary>单次请求把 URL（可选 Range）流式写进 dest：每次 ReadAsync 单独过 StallAsync 空闲看门狗，限速逐块生效。</summary>
    private static async Task<long> StreamSegmentCoreAsync(HttpClient client, DownloadOptions o,
        string url, long from, long to, RateLimiter? limiter, Stream dest, CancellationToken ct,
        Action<long>? onChunk)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new FatalHttpException("invalid segment URL");

        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
        ApplyHeaders(req, o);
        if (from >= 0)
            req.Headers.Range = new RangeHeaderValue(from, to >= from ? to : null);

        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var resp = await StallAsync(watchdog, ct,
            t => client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, t), "连接超时");
        ValidateSegmentResponse(resp, from, to);

        long? expected = from >= 0 && to >= from
            ? to - from + 1
            : (resp.Content.Headers.ContentLength is long cl && cl >= 0 ? cl : null);

        using var stream = await StallAsync(watchdog, ct,
            t => resp.Content.ReadAsStreamAsync(t), "连接超时");

        long written = 0;
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int want = limiter != null ? limiter.ReadSize(buffer.Length) : buffer.Length;
                if (expected.HasValue)
                {
                    long rem = expected.Value - written;
                    if (rem <= 0) break;
                    want = (int)Math.Min(want, rem);
                }
                if (want <= 0) break;
                int n = await StallAsync(watchdog, ct,
                    t => stream.ReadAsync(buffer.AsMemory(0, want), t), "读取超时");
                if (n <= 0) break;
                if (limiter != null) await limiter.WaitAsync(n, ct);
                try
                {
                    await dest.WriteAsync(buffer.AsMemory(0, n), ct);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception wex) when (dest is FileStream)
                {
                    throw new DiskWriteException("分片写盘失败：" + wex.Message, wex);
                }
                written += n;
                onChunk?.Invoke(n);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        if (dest is FileStream fsOut)
        {
            try { await fsOut.FlushAsync(ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception fex) { throw new DiskWriteException("分片落盘失败：" + fex.Message, fex); }
        }

        if (expected.HasValue && written != expected.Value)
            throw new IOException("分片长度不符（收到 " + written + " / 预期 " + expected.Value + " 字节）");
        if (written == 0)
            throw new IOException("分片为空（0 字节）");
        return written;
    }

    /// <summary>单次尝试把分片写入 targetFile.tmp 再改名；任何失败回滚已计入的进度字节并清理 .tmp。重试次数由调用方的队列预算控制。</summary>
    private static async Task<long> FetchSegmentFileOnceAsync(HttpClient client, DownloadOptions o,
        string url, long from, long to, RateLimiter? limiter, string targetFile,
        CancellationToken ct, Action<long>? onProgressDelta)
    {
        string tmp = targetFile + ".tmp";
        long attemptBytes = 0;
        try
        {
            await using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None,
                             64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await StreamSegmentCoreAsync(client, o, url, from, to, limiter, fs, ct, n =>
                {
                    attemptBytes += n;
                    onProgressDelta?.Invoke(n);
                });
            }
            try { File.Move(tmp, targetFile, true); }
            catch (Exception mex) { throw new DiskWriteException("分片改名失败：" + mex.Message, mex); }
            return new FileInfo(targetFile).Length;
        }
        catch (Exception)
        {
            onProgressDelta?.Invoke(-attemptBytes);
            TryDeleteQuiet(tmp);
            throw;
        }
    }

    private static int SegmentRetryDelayMs(Exception ex, int attemptNumber)
    {
        if (ex is RetryAfterException ra && ra.RetryAfter.HasValue)
            return (int)Math.Clamp(ra.RetryAfter.Value.TotalMilliseconds, 50, 120_000);
        return Math.Min(8000, 400 * Math.Max(1, attemptNumber)) + Random.Shared.Next(0, 150);
    }

    private static void TryDeleteQuiet(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private sealed record Variant(string Url, long Bandwidth);

    private static List<Variant> ParseVariants(string text, string baseUrl)
    {
        var list = new List<Variant>();
        var lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (!line.StartsWith("#EXT-X-STREAM-INF", StringComparison.OrdinalIgnoreCase)) continue;
            // 按属性名取值：直接搜 "BANDWIDTH=" 会先命中 AVERAGE-BANDWIDTH。
            long bandwidth = 0;
            int colon = line.IndexOf(':');
            if (colon >= 0 && ParseAttributes(line.Substring(colon + 1)).TryGetValue("BANDWIDTH", out var bw))
                long.TryParse(bw, NumberStyles.Integer, CultureInfo.InvariantCulture, out bandwidth);
            for (int j = i + 1; j < lines.Length; j++)
            {
                string next = lines[j].Trim();
                if (next.Length == 0 || next.StartsWith('#')) continue;
                if (Uri.TryCreate(new Uri(baseUrl), next, out var abs))
                    list.Add(new Variant(abs.ToString(), bandwidth));
                break;
            }
        }
        return list;
    }

    private static List<HlsSegment> ParseMedia(string text, string baseUrl, out string mapUri,
        out bool isFmp4, out bool hasEnd, out long mapOffset, out long mapLength)
    {
        var list = new List<HlsSegment>();
        var baseUri = new Uri(baseUrl);
        mapUri = "";
        isFmp4 = false;
        hasEnd = false;
        mapOffset = -1;
        mapLength = 0;
        long sequence = 0;
        string keyUri = "";
        string ivHex = "";
        long pendingLength = 0;
        long pendingOffset = -1;
        var nextOffset = new Dictionary<string, long>(StringComparer.Ordinal);

        foreach (var raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("#EXT-X-MEDIA-SEQUENCE:", StringComparison.OrdinalIgnoreCase))
            {
                int colon = line.IndexOf(':');
                long.TryParse(line.Substring(colon + 1).Trim(), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out sequence);
                continue;
            }
            if (line.StartsWith("#EXT-X-KEY:", StringComparison.OrdinalIgnoreCase))
            {
                var attrs = ParseAttributes(line.Substring(11));
                string method = attrs.TryGetValue("METHOD", out var m) ? m.ToUpperInvariant() : "NONE";
                if (method == "AES-128")
                {
                    keyUri = attrs.TryGetValue("URI", out var ku) &&
                             Uri.TryCreate(baseUri, ku, out var kabs) ? kabs.ToString() : "";
                    ivHex = attrs.TryGetValue("IV", out var iv) ? iv : "";
                    if (keyUri.Length == 0) throw new IOException("播放列表的加密信息缺少密钥地址");
                }
                else if (method != "NONE")
                {
                    throw new IOException("不支持的 HLS 加密方式：" + method);
                }
                else
                {
                    keyUri = "";
                    ivHex = "";
                }
                continue;
            }
            if (line.StartsWith("#EXT-X-MAP:", StringComparison.OrdinalIgnoreCase))
            {
                var attrs = ParseAttributes(line.Substring(11));
                if (attrs.TryGetValue("URI", out var mu) &&
                    Uri.TryCreate(baseUri, mu, out var mabs))
                {
                    mapUri = mabs.ToString();
                    isFmp4 = true;
                    if (attrs.TryGetValue("BYTERANGE", out var br))
                        ParseByteRange(br, ref mapLength, ref mapOffset);
                }
                continue;
            }
            if (line.StartsWith("#EXT-X-BYTERANGE:", StringComparison.OrdinalIgnoreCase))
            {
                ParseByteRange(line.Substring(17), ref pendingLength, ref pendingOffset);
                continue;
            }
            if (line.Equals("#EXT-X-ENDLIST", StringComparison.OrdinalIgnoreCase))
            {
                hasEnd = true;
                continue;
            }
            if (line[0] == '#') continue;

            if (Uri.TryCreate(baseUri, line, out var abs))
            {
                string url = abs.ToString();
                long offset = -1;
                long length = 0;
                if (pendingLength > 0)
                {
                    length = pendingLength;
                    offset = pendingOffset >= 0
                        ? pendingOffset
                        : nextOffset.TryGetValue(url, out var next) ? next : 0;
                    nextOffset[url] = offset + length;
                    pendingLength = 0;
                    pendingOffset = -1;
                }
                list.Add(new HlsSegment
                {
                    Url = url,
                    KeyUri = keyUri,
                    IvHex = ivHex,
                    Sequence = sequence + list.Count,
                    ByteOffset = offset,
                    ByteLength = length
                });
            }
        }
        return list;
    }

    private static void ParseByteRange(string value, ref long length, ref long offset)
    {
        string text = value.Trim().Trim('"');
        int at = text.IndexOf('@');
        string lenPart = at >= 0 ? text.Substring(0, at) : text;
        string offPart = at >= 0 ? text.Substring(at + 1) : "";
        if (long.TryParse(lenPart.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long len) &&
            len > 0)
            length = len;
        if (offPart.Length > 0 &&
            long.TryParse(offPart.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long off) &&
            off >= 0)
            offset = off;
    }

    private static Dictionary<string, string> ParseAttributes(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        bool quoted = false;
        var parts = new List<string>();
        foreach (char c in text)
        {
            if (c == '"') quoted = !quoted;
            if (c == ',' && !quoted)
            {
                parts.Add(sb.ToString());
                sb.Clear();
            }
            else sb.Append(c);
        }
        if (sb.Length > 0) parts.Add(sb.ToString());
        foreach (var part in parts)
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) continue;
            map[part.Substring(0, eq).Trim()] = part.Substring(eq + 1).Trim().Trim('"');
        }
        return map;
    }

    /// <summary>单次尝试下载一个 HLS 分片到 targetBin（未加密直接流落盘；AES-128 先下密文再本地流式解密），返回落盘分片字节数。</summary>
    private static async Task<long> FetchHlsSegmentToFileOnceAsync(HttpClient client, DownloadOptions o,
        HlsSegment seg, ConcurrentDictionary<string, byte[]> keys, SemaphoreSlim keySem, RateLimiter limiter,
        string targetBin, CancellationToken ct, Action<long>? onDelta)
    {
        long from = seg.ByteOffset;
        long to = seg.ByteLength > 0 && from >= 0 ? from + seg.ByteLength - 1 : -1;
        if (string.IsNullOrEmpty(seg.KeyUri))
            return await FetchSegmentFileOnceAsync(client, o, seg.Url, from, to, limiter, targetBin, ct, onDelta);

        string cipherFile = targetBin + ".cipher";
        string plainTmp = targetBin + ".tmp";
        try
        {
            long encLen = await FetchSegmentFileOnceAsync(client, o, seg.Url, from, to, limiter, cipherFile, ct, onDelta);
            byte[] key = await GetHlsKeyAsync(client, o, seg.KeyUri, keys, keySem, ct);
            byte[] iv = ParseIv(seg.IvHex, seg.Sequence);
            await DecryptAesFileAsync(cipherFile, plainTmp, key, iv, ct);
            File.Move(plainTmp, targetBin, true);
            return encLen;
        }
        finally
        {
            TryDeleteQuiet(cipherFile);
            TryDeleteQuiet(plainTmp);
        }
    }

    private static async Task<byte[]> GetHlsKeyAsync(HttpClient client, DownloadOptions o,
        string keyUri, ConcurrentDictionary<string, byte[]> keys, SemaphoreSlim keySem, CancellationToken ct)
    {
        await keySem.WaitAsync(ct);
        try
        {
            if (keys.TryGetValue(keyUri, out var cached) && cached.Length == 16) return cached;
            byte[] key = await FetchBytesAsync(client, o, keyUri, ct);
            if (key.Length != 16) throw new FatalHttpException("AES-128 密钥长度不是 16 字节");
            keys[keyUri] = key;
            return key;
        }
        finally
        {
            keySem.Release();
        }
    }

    private static async Task DecryptAesFileAsync(string cipherPath, string plainTmpPath,
        byte[] key, byte[] iv, CancellationToken ct)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        using var dec = aes.CreateDecryptor();

        await using var inFs = new FileStream(cipherPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using (var outFs = new FileStream(plainTmpPath, FileMode.Create, FileAccess.Write, FileShare.None,
                         64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            using (var crypto = new CryptoStream(outFs, dec, CryptoStreamMode.Write, leaveOpen: true))
            {
                var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
                try
                {
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        int n = await inFs.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
                        if (n <= 0) break;
                        await crypto.WriteAsync(buffer.AsMemory(0, n), ct);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
                crypto.FlushFinalBlock();
            }
            try { await outFs.FlushAsync(ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { throw new DiskWriteException("解密写盘失败：" + ex.Message, ex); }
        }
    }

    private static byte[] ParseIv(string hex, long sequence)
    {
        string clean = (hex ?? "").Trim();
        if (clean.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            clean = clean.Substring(2);
        if (clean.Length >= 2)
        {
            try
            {
                byte[] raw = Convert.FromHexString(clean);
                if (raw.Length == 16) return raw;
                if (raw.Length < 16)
                {
                    byte[] padded = new byte[16];
                    Buffer.BlockCopy(raw, 0, padded, 16 - raw.Length, raw.Length);
                    return padded;
                }
            }
            catch
            {
                // fall through to sequence IV
            }
        }
        byte[] iv = new byte[16];
        long n = sequence;
        for (int i = 15; i >= 8; i--)
        {
            iv[i] = (byte)(n & 0xFF);
            n >>= 8;
        }
        return iv;
    }

    private static async Task CopyHashedAsync(string path, FileStream outFs, HashAlgorithm sha,
        byte[] buffer, CancellationToken ct)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
        while (true)
        {
            int n = await fs.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
            if (n <= 0) break;
            sha.TransformBlock(buffer, 0, n, null, 0);
            await outFs.WriteAsync(buffer.AsMemory(0, n), ct);
        }
    }
}
