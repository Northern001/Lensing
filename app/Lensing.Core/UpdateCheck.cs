using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Lensing.App;

public sealed class UpdateInfo
{
    public bool Ok;
    public string Error = "";
    public bool Available;
    public string LatestVersion = "";
    public string Tag = "";
    public string ReleaseUrl = "";
    public string ZipName = "";
    public string ZipUrl = "";
    public string SumsUrl = "";
}

/// <summary>GitHub Releases 更新检查 / 下载（CLI --check-update / --update）。</summary>
public static class UpdateCheck
{
    public const string DefaultApi = "https://api.github.com/repos/Northern001/Lensing/releases?per_page=10";

    public static string ApiUrl()
    {
        string env = (Environment.GetEnvironmentVariable("LENSING_UPDATE_API") ?? "").Trim();
        return env.Length > 0 ? env : DefaultApi;
    }

    public static string NormalizeVersion(string tag)
    {
        string v = (tag ?? "").Trim();
        if (v.StartsWith("v", StringComparison.OrdinalIgnoreCase)) v = v.Substring(1);
        int dash = v.IndexOf('-');
        if (dash >= 0) v = v.Substring(0, dash);
        return v;
    }

    public static int CompareVersions(string a, string b)
    {
        var pa = NormalizeVersion(a).Split('.');
        var pb = NormalizeVersion(b).Split('.');
        int n = Math.Max(pa.Length, pb.Length);
        for (int i = 0; i < n; i++)
        {
            int x = i < pa.Length && int.TryParse(pa[i], out int xi) ? xi : 0;
            int y = i < pb.Length && int.TryParse(pb[i], out int yi) ? yi : 0;
            if (x != y) return x < y ? -1 : 1;
        }
        return 0;
    }

    private static HttpClient MakeClient(string proxy)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(15)
        };
        string p = (proxy ?? "").Trim();
        if (p.Length > 0)
        {
            string spec = p.Contains("://", StringComparison.Ordinal) ? p : "http://" + p;
            if (Uri.TryCreate(spec, UriKind.Absolute, out var pu)) handler.Proxy = new WebProxy(pu);
        }
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Lensing/" + CoreEnv.Version);
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
        return client;
    }

    public static UpdateInfo Check(string currentVersion, string proxy)
    {
        var info = new UpdateInfo();
        try
        {
            using var client = MakeClient(proxy);
            string body = client.GetStringAsync(ApiUrl()).GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(body);
            var releases = new List<JsonElement>();
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in doc.RootElement.EnumerateArray()) releases.Add(e);
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                releases.Add(doc.RootElement);
            }
            foreach (var rel in releases)
            {
                string tag = rel.TryGetProperty("tag_name", out var t) ? (t.GetString() ?? "") : "";
                if (tag.Length == 0) continue;
                string ver = NormalizeVersion(tag);
                string wantZip = "Lensing-" + ver + "-win64.zip";
                string zipName = "", zipUrl = "", sumsUrl = "";
                if (rel.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in assets.EnumerateArray())
                    {
                        string name = a.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
                        string browser = a.TryGetProperty("browser_download_url", out var b) ? (b.GetString() ?? "") : "";
                        string apiUrl = a.TryGetProperty("url", out var u) ? (u.GetString() ?? "") : "";
                        string url = browser.Length > 0 ? browser : apiUrl;
                        if (name == wantZip || (name.EndsWith("-win64.zip", StringComparison.OrdinalIgnoreCase) && zipName.Length == 0))
                        {
                            zipName = name;
                            zipUrl = url;
                        }
                        if (name == "SHA256SUMS.txt") sumsUrl = url;
                    }
                }
                if (zipUrl.Length == 0) continue;
                info.Ok = true;
                info.Tag = tag;
                info.LatestVersion = ver;
                info.ReleaseUrl = rel.TryGetProperty("html_url", out var h) ? (h.GetString() ?? "") : "";
                info.ZipName = zipName;
                info.ZipUrl = zipUrl;
                info.SumsUrl = sumsUrl;
                info.Available = CompareVersions(ver, currentVersion) > 0;
                return info;
            }
            info.Error = "没有找到带 win64 安装包的发布版本";
            return info;
        }
        catch (Exception ex)
        {
            info.Error = "更新检查失败: " + ex.Message;
            return info;
        }
    }

    /// <summary>下载 win64 zip，按 SHA256SUMS.txt 校验，解压到临时目录并起一个等本进程退出后替换文件的脚本。</summary>
    public static bool PrepareUpdate(UpdateInfo info, string proxy, Action<int>? progress, out string error)
    {
        error = "";
        try
        {
            if (info.SumsUrl.Length == 0) { error = "无法获取 SHA256SUMS.txt，已取消自动更新（请手动下载）"; return false; }
            using var client = MakeClient(proxy);
            string sums = client.GetStringAsync(info.SumsUrl).GetAwaiter().GetResult();
            string wanted = info.ZipName;
            string? wantHash = null;
            foreach (var line in sums.Split('\n'))
            {
                string l = line.Trim();
                int sp = l.IndexOf(' ');
                if (sp <= 0) continue;
                string hash = l.Substring(0, sp).Trim().ToLowerInvariant();
                string name = l.Substring(sp).Trim().TrimStart('*');
                if (name == wanted) { wantHash = hash; break; }
            }
            if (wantHash == null) { error = "SHA256SUMS.txt 中没有该版本的校验和"; return false; }

            string temp = Path.Combine(Path.GetTempPath(), "Lensing-update-" + info.LatestVersion);
            Directory.CreateDirectory(temp);
            string zipPath = Path.Combine(temp, info.ZipName);
            using (var resp = client.GetAsync(info.ZipUrl, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
            using (var fs = File.Create(zipPath))
            {
                resp.EnsureSuccessStatusCode();
                using var s = resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult();
                var buf = new byte[81920];
                long total = resp.Content.Headers.ContentLength ?? 0, done = 0;
                int n, lastPct = -10;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    fs.Write(buf, 0, n);
                    done += n;
                    if (total > 0)
                    {
                        int pct = (int)(done * 100 / total);
                        if (pct >= lastPct + 10 || pct == 100) { lastPct = pct; progress?.Invoke(pct); }
                    }
                }
            }
            string got;
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(zipPath))
                got = Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
            if (got != wantHash) { error = "更新包 SHA-256 校验失败"; return false; }

            string extractDir = Path.Combine(temp, "x");
            if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true);
            ZipFile.ExtractToDirectory(zipPath, extractDir);
            string appDir = CoreEnv.AppDir;
            string ps = Path.Combine(temp, "apply.ps1");
            string script =
                "$ErrorActionPreference='SilentlyContinue'\n" +
                "try { Wait-Process -Id " + Environment.ProcessId + " -Timeout 120 } catch {}\n" +
                "Start-Sleep -Milliseconds 500\n" +
                "Copy-Item -Path '" + extractDir.Replace("'", "''") + "\\*' -Destination '" + appDir.Replace("'", "''") +
                "' -Recurse -Force -Exclude 'Lensing.ini','Lensing.tasks.json','app.log','resolvers','extractors'\n";
            File.WriteAllText(ps, script, new UTF8Encoding(false));
            Process.Start(new ProcessStartInfo("powershell.exe",
                "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + ps + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            });
            return true;
        }
        catch (Exception ex)
        {
            error = "下载更新失败: " + ex.Message;
            return false;
        }
    }
}
