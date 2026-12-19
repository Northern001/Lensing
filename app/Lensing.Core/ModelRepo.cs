using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace Lensing.App;

public sealed record ModelFile(string Path, long Size, string Sha256, string PrimaryUrl, string MirrorUrl);

public sealed record ModelListing(bool Ok, string Error, string Repo, string Note, string[] Bases, List<ModelFile> Files);

/// <summary>
/// HuggingFace / ModelScope 模型仓库（P1-5）：文件清单、下载地址与镜像。
/// 支持链接：https://huggingface.co/owner/repo（可带 /tree/&lt;rev&gt;）、https://hf-mirror.com/owner/repo、
/// https://modelscope.cn/models/owner/repo。HuggingFace 优先官方 API，失败自动改走 hf-mirror.com；
/// 下载阶段两个基址互为主备。测试/自建镜像可用 LENSING_HF_ENDPOINT、LENSING_HF_MIRROR、LENSING_MS_ENDPOINT 覆盖。
/// </summary>
public static class ModelRepo
{
    private static readonly HashSet<string> ReservedHf = new(StringComparer.OrdinalIgnoreCase)
    {
        "datasets", "spaces", "papers", "api", "docs", "blog", "settings", "login", "join",
        "organizations", "collections", "posts", "tasks", "learn", "course", "pricing", "new"
    };

    public static string HfEndpoint => Env("LENSING_HF_ENDPOINT", "https://huggingface.co");
    public static string HfMirror => Env("LENSING_HF_MIRROR", "https://hf-mirror.com");
    public static string MsEndpoint => Env("LENSING_MS_ENDPOINT", "https://modelscope.cn");

    private static string Env(string key, string def)
    {
        string v = (Environment.GetEnvironmentVariable(key) ?? "").Trim().TrimEnd('/');
        return v.Length > 0 ? v : def;
    }

    public static bool TryParse(string? url, out string kind, out string owner, out string name, out string revision)
    {
        kind = ""; owner = ""; name = ""; revision = "";
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        string host = uri.Host.ToLowerInvariant();
        var seg = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.UnescapeDataString).ToList();
        if (host is "huggingface.co" or "www.huggingface.co" or "hf.co" or "hf-mirror.com" or "www.hf-mirror.com")
        {
            if (seg.Count < 2 || ReservedHf.Contains(seg[0])) return false;
            kind = "hf"; owner = seg[0]; name = TrimRepo(seg[1]); revision = "main";
            if (seg.Count >= 4 && seg[2] == "tree") revision = seg[3];
            return owner.Length > 0 && name.Length > 0 && revision.Length > 0;
        }
        if (host is "modelscope.cn" or "www.modelscope.cn")
        {
            if (seg.Count < 3 || seg[0] != "models") return false;
            kind = "modelscope"; owner = seg[1]; name = TrimRepo(seg[2]); revision = "master";
            return owner.Length > 0 && name.Length > 0;
        }
        return false;
    }

    public static async Task<ModelListing> ListAsync(string url, CancellationToken ct)
    {
        if (!TryParse(url, out string kind, out string owner, out string name, out string rev))
            return new ModelListing(false, "不是 HuggingFace / ModelScope 模型仓库链接（示例：https://huggingface.co/owner/repo）",
                "", "", Array.Empty<string>(), new List<ModelFile>());
        try
        {
            return kind == "hf"
                ? await ListHfAsync(owner, name, rev, ct)
                : await ListMsAsync(owner, name, rev, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return new ModelListing(false, ex.Message, owner + "/" + name, "", Array.Empty<string>(), new List<ModelFile>());
        }
    }

    private static async Task<ModelListing> ListHfAsync(string owner, string name, string rev, CancellationToken ct)
    {
        string repo = owner + "/" + name;
        string first = HfEndpoint, second = HfMirror;
        var bases = new List<string> { first };
        if (!string.Equals(first, second, StringComparison.OrdinalIgnoreCase)) bases.Add(second);
        string lastErr = "";
        foreach (string baseUrl in bases)
        {
            string api = baseUrl + "/api/models/" + Uri.EscapeDataString(owner) + "/" + Uri.EscapeDataString(name)
                       + "/tree/" + Uri.EscapeDataString(rev) + "?recursive=true";
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(12));
                using var client = NewClient();
                string json = await client.GetStringAsync(api, cts.Token);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                {
                    lastErr = HostLabel(baseUrl) + ": API 返回的不是文件列表";
                    continue;
                }
                var files = new List<ModelFile>();
                // 官方 API 可用时用 hf-mirror 作为下载镜像；已经回退到 hf-mirror 时不再把刚失败的官方地址当镜像（免得每个文件都等镜像探测超时）。
                string other = string.Equals(baseUrl, first, StringComparison.OrdinalIgnoreCase) &&
                               !string.Equals(first, second, StringComparison.OrdinalIgnoreCase) ? second : "";
                string prefix = baseUrl + "/" + Uri.EscapeDataString(owner) + "/" + Uri.EscapeDataString(name)
                              + "/resolve/" + Uri.EscapeDataString(rev) + "/";
                string mirrorPrefix = other.Length > 0
                    ? other + "/" + Uri.EscapeDataString(owner) + "/" + Uri.EscapeDataString(name)
                      + "/resolve/" + Uri.EscapeDataString(rev) + "/"
                    : "";
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (el.ValueKind != JsonValueKind.Object || Str(el, "type") != "file") continue;
                    string path = Str(el, "path");
                    if (path.Length == 0) continue;
                    long size = (long)Num(el, "size");
                    string sha = "";
                    if (el.TryGetProperty("lfs", out var lfs) && lfs.ValueKind == JsonValueKind.Object)
                    {
                        string oid = Str(lfs, "oid").ToLowerInvariant();
                        if (IsSha256(oid)) sha = oid;
                    }
                    string rel = EscapePath(path);
                    files.Add(new ModelFile(path, size, sha, prefix + rel, mirrorPrefix.Length > 0 ? mirrorPrefix + rel : ""));
                }
                string mirrorHost = "";
                if (mirrorPrefix.Length > 0 && Uri.TryCreate(mirrorPrefix, UriKind.Absolute, out var mu))
                    mirrorHost = mu.Host;
                string note = "HuggingFace · " + repo + " · " + files.Count + " 个文件"
                            + (mirrorHost.Length > 0 ? "（镜像：" + mirrorHost + "）" : "");
                var ordered = new List<string> { baseUrl };
                if (other.Length > 0) ordered.Add(other);
                return new ModelListing(true, "", repo, note, ordered.ToArray(), files);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                lastErr = HostLabel(baseUrl) + ": " + ex.Message;
            }
        }
        return new ModelListing(false, "读取 HuggingFace 仓库失败（" + lastErr + "）", repo, "", Array.Empty<string>(), new List<ModelFile>());
    }

    private static async Task<ModelListing> ListMsAsync(string owner, string name, string rev, CancellationToken ct)
    {
        string repo = owner + "/" + name;
        string baseUrl = MsEndpoint;
        string api = baseUrl + "/api/v1/models/" + Uri.EscapeDataString(owner) + "/" + Uri.EscapeDataString(name)
                   + "/repo/files?Revision=" + Uri.EscapeDataString(rev) + "&Recursive=true";
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            using var client = NewClient();
            string json = await client.GetStringAsync(api, cts.Token);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("Success", out var okEl) || okEl.ValueKind != JsonValueKind.True)
            {
                string msg = root.ValueKind == JsonValueKind.Object ? Str(root, "Message") : "";
                return new ModelListing(false, "读取 ModelScope 仓库失败" + (msg.Length > 0 ? "：" + msg : ""),
                    repo, "", Array.Empty<string>(), new List<ModelFile>());
            }
            var files = new List<ModelFile>();
            if (root.TryGetProperty("Data", out var data) && data.ValueKind == JsonValueKind.Object &&
                data.TryGetProperty("Files", out var fa) && fa.ValueKind == JsonValueKind.Array)
            {
                string prefix = baseUrl + "/models/" + Uri.EscapeDataString(owner) + "/" + Uri.EscapeDataString(name)
                              + "/resolve/" + Uri.EscapeDataString(rev) + "/";
                foreach (var el in fa.EnumerateArray())
                {
                    if (el.ValueKind != JsonValueKind.Object) continue;
                    string type = Str(el, "Type");
                    if (type.Length > 0 && type != "blob") continue;
                    string path = Str(el, "Path");
                    if (path.Length == 0) path = Str(el, "Name");
                    if (path.Length == 0) continue;
                    long size = (long)Num(el, "Size");
                    string sha = Str(el, "Sha256").ToLowerInvariant();
                    if (!IsSha256(sha)) sha = "";
                    files.Add(new ModelFile(path, size, sha, prefix + EscapePath(path), ""));
                }
            }
            string note = "ModelScope · " + repo + " · " + files.Count + " 个文件";
            return new ModelListing(true, "", repo, note, new[] { baseUrl }, files);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return new ModelListing(false, "读取 ModelScope 仓库失败：" + ex.Message, repo, "", Array.Empty<string>(), new List<ModelFile>());
        }
    }

    private static HttpClient NewClient()
    {
        var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Lensing/" + CoreEnv.Version);
        http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json, */*");
        return http;
    }

    private static string HostLabel(string baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var u) ? u.Host : baseUrl;

    private static string TrimRepo(string name) =>
        name.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 4) : name;

    private static string EscapePath(string path) =>
        string.Join("/", path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.EscapeDataString));

    private static bool IsSha256(string s)
    {
        if (s.Length != 64) return false;
        foreach (char c in s)
            if (!Uri.IsHexDigit(c)) return false;
        return true;
    }

    private static string Str(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var p)) return "";
        return p.ValueKind switch
        {
            JsonValueKind.String => p.GetString() ?? "",
            JsonValueKind.Number => p.GetRawText(),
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
}
