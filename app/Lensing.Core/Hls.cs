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
        bool resume = !o.Force && o.ResumeOutput && File.Exists(indexFile) && File.ReadAllText(indexFile) == fingerprint;
        if (!resume)
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            Directory.CreateDirectory(tempDir);
            File.WriteAllText(indexFile, fingerprint);
        }

        long bytes = 0;
        int completed = 0;
        var keyCache = new ConcurrentDictionary<string, byte[]>(StringComparer.Ordinal);
        var limiter = new RateLimiter(o.LimitBytesPerSec);
        var pump = new ProgressPump(progress, () => Interlocked.Read(ref bytes), () => 0,
            () => segments.Count > 0 ? Interlocked.CompareExchange(ref completed, 0, 0) / (double)segments.Count : null);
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

            int next = -1;
            int workers = Math.Max(1, Math.Min(Math.Clamp(o.Threads, DownloadLimits.MinThreads, DownloadLimits.MaxThreads), segments.Count));
            var tasks = new List<Task>();
            Exception? failure = null;
            using var workCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            for (int w = 0; w < workers; w++)
            {
                tasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        while (true)
                        {
                            int i = Interlocked.Increment(ref next);
                            if (i >= segments.Count) break;
                            string file = Path.Combine(tempDir, "seg-" + i.ToString("00000", CultureInfo.InvariantCulture) + ".bin");
                            var existing = new FileInfo(file);
                            long length;
                            if (existing.Exists)
                            {
                                length = existing.Length;
                            }
                            else
                            {
                                byte[] data = await DownloadSegmentAsync(client, o, segments[i], keyCache,
                                    limiter, workCts.Token);
                                // 先写临时名再改名：存在 .bin 就代表这个切片是完整的。
                                await File.WriteAllBytesAsync(file + ".tmp", data, workCts.Token);
                                File.Move(file + ".tmp", file, true);
                                length = data.Length;
                            }
                            Interlocked.Add(ref bytes, length);
                            Interlocked.Increment(ref completed);
                        }
                    }
                    catch (OperationCanceledException) when (workCts.IsCancellationRequested)
                    {
                        // 用户取消，或别的切片已经失败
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
                outFs.Flush(true);
                sha256.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                sha = sha256.Hash != null ? Convert.ToHexString(sha256.Hash).ToLowerInvariant() : "";
            }
            File.Move(tempOut, output, true);
            long size = new FileInfo(output).Length;
            try { Directory.Delete(tempDir, true); } catch { }
            pump.Dispose();
            progress?.Report(new DownloadProgress { Done = size, Total = size });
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

    private async Task<byte[]> FetchBytesAsync(HttpClient client, DownloadOptions o, string url,
        CancellationToken ct, long from = -1, long to = -1, RateLimiter? limiter = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(url));
        ApplyHeaders(req, o);
        if (from >= 0)
            req.Headers.Range = new RangeHeaderValue(from, to >= from ? to : null);
        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var resp = await StallAsync(watchdog, ct,
            t => client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, t), "连接超时");
        resp.EnsureSuccessStatusCode();
        if (limiter == null)
            return await StallAsync(watchdog, ct, t => resp.Content.ReadAsByteArrayAsync(t), "读取超时");

        using var stream = await StallAsync(watchdog, ct, t => resp.Content.ReadAsStreamAsync(t), "连接超时");
        using var data = new MemoryStream();
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            int n;
            while ((n = await StallAsync(watchdog, ct,
                t => stream.ReadAsync(buffer.AsMemory(0, limiter.ReadSize(buffer.Length)), t), "读取超时")) > 0)
            {
                await limiter.WaitAsync(n, ct);
                data.Write(buffer, 0, n);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        return data.ToArray();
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

    private async Task<byte[]> DownloadSegmentAsync(HttpClient client, DownloadOptions o,
        HlsSegment seg, ConcurrentDictionary<string, byte[]> keys, RateLimiter limiter, CancellationToken ct)
    {
        Exception? last = null;
        for (int attempt = 0; attempt <= 3; attempt++)
        {
            try
            {
                long from = seg.ByteOffset;
                long to = seg.ByteLength > 0 && from >= 0 ? from + seg.ByteLength - 1 : -1;
                byte[] data = await FetchBytesAsync(client, o, seg.Url, ct, from, to, limiter);
                if (data.Length == 0) throw new IOException("空切片");
                if (seg.ByteLength > 0 && data.Length != seg.ByteLength)
                    throw new IOException("切片 Range 长度不符");
                if (!string.IsNullOrEmpty(seg.KeyUri))
                {
                    byte[] key = keys.GetOrAdd(seg.KeyUri, _ => new byte[0]);
                    if (key.Length == 0)
                    {
                        key = await FetchBytesAsync(client, o, seg.KeyUri, ct);
                        if (key.Length != 16) throw new IOException("AES-128 密钥长度不是 16 字节");
                        keys[seg.KeyUri] = key;
                    }
                    byte[] iv = ParseIv(seg.IvHex, seg.Sequence);
                    using var aes = Aes.Create();
                    aes.Key = key;
                    aes.IV = iv;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    using var dec = aes.CreateDecryptor();
                    data = dec.TransformFinalBlock(data, 0, data.Length);
                }
                return data;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                last = ex;
                await Task.Delay(350 * (attempt + 1), ct);
            }
        }
        throw new IOException("切片下载失败：" + last?.Message, last);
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
