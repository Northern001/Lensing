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
        using var client = CreateClient(o, 8);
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
            return Fail("播放列表里没有可下载的切片");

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
        string tempDir = output + ".lensing-hls";
        if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        Directory.CreateDirectory(tempDir);

        long bytes = 0;
        int completed = 0;
        var keyCache = new ConcurrentDictionary<string, byte[]>(StringComparer.Ordinal);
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
                        (mapOffset >= 0 ? mapOffset : 0) + mapLength - 1)
                    : await FetchBytesAsync(client, o, mapUri, ct);
                await File.WriteAllBytesAsync(initPath, init, ct);
                Interlocked.Add(ref bytes, init.Length);
            }

            int next = -1;
            int workers = Math.Min(6, segments.Count);
            var tasks = new List<Task>();
            for (int w = 0; w < workers; w++)
            {
                tasks.Add(Task.Run(async () =>
                {
                    while (true)
                    {
                        int i = Interlocked.Increment(ref next);
                        if (i >= segments.Count) break;
                        var seg = segments[i];
                        string file = Path.Combine(tempDir, "seg-" + i.ToString("00000", CultureInfo.InvariantCulture) + ".bin");
                        byte[] data = await DownloadSegmentAsync(client, o, seg, keyCache, ct);
                        await File.WriteAllBytesAsync(file, data, ct);
                        Interlocked.Add(ref bytes, data.Length);
                        Interlocked.Increment(ref completed);
                    }
                }));
            }
            await Task.WhenAll(tasks);
            ct.ThrowIfCancellationRequested();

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

            return new DownloadResult
            {
                Ok = true, ExitCode = 0, OutputPath = output, Size = size, Sha256 = sha,
                Seconds = sw.Elapsed.TotalSeconds,
                Note = hasEnd ? "" : "直播播放列表：已保存当前可见的 " + segments.Count + " 个切片"
            };
        }
        catch (OperationCanceledException)
        {
            try { Directory.Delete(tempDir, true); } catch { }
            throw;
        }
        finally
        {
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
            string path = Path.Combine(parent, name);
            if (o.Force) return path;
            if (Directory.Exists(path + ".lensing-hls")) return path;
            return UniquePath(path);
        }
        return UniquePath(Path.Combine(dir, suggested + ext));
    }

    private async Task<(string Text, string FinalUrl)> FetchTextAsync(HttpClient client,
        DownloadOptions o, string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(url));
        ApplyHeaders(req, o);
        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        string text = await resp.Content.ReadAsStringAsync(ct);
        return (text, resp.RequestMessage?.RequestUri?.ToString() ?? url);
    }

    private async Task<byte[]> FetchBytesAsync(HttpClient client, DownloadOptions o, string url,
        CancellationToken ct, long from = -1, long to = -1)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(url));
        ApplyHeaders(req, o);
        if (from >= 0)
            req.Headers.Range = new RangeHeaderValue(from, to >= from ? to : null);
        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsByteArrayAsync(ct);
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
            long bandwidth = 0;
            int bi = line.IndexOf("BANDWIDTH=", StringComparison.OrdinalIgnoreCase);
            if (bi >= 0)
            {
                bi += 10;
                int end = bi;
                while (end < line.Length && char.IsDigit(line[end])) end++;
                long.TryParse(line.AsSpan(bi, end - bi), NumberStyles.Integer, CultureInfo.InvariantCulture, out bandwidth);
            }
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
                long.TryParse(line.Substring(21).Trim(), NumberStyles.Integer,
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
        HlsSegment seg, ConcurrentDictionary<string, byte[]> keys, CancellationToken ct)
    {
        Exception? last = null;
        for (int attempt = 0; attempt <= 3; attempt++)
        {
            try
            {
                long from = seg.ByteOffset;
                long to = seg.ByteLength > 0 && from >= 0 ? from + seg.ByteLength - 1 : -1;
                byte[] data = await FetchBytesAsync(client, o, seg.Url, ct, from, to);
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
