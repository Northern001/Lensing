using System.Diagnostics;
using System.IO;
using System.Text;

namespace Lensing.App;

// FTP/FTPS：和 C++ 版一样交给 Windows 自带的 curl.exe（Schannel），支持续传（REST）与代理（含 socks5://）。
public sealed partial class DownloadEngine
{
    private static string? FindCurlExe()
    {
        try
        {
            string sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string p = Path.Combine(sys, "curl.exe");
            if (File.Exists(p)) return p;
        }
        catch { }
        string pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var raw in pathVar.Split(';'))
        {
            string d = raw.Trim().Trim('"');
            if (d.Length == 0) continue;
            try
            {
                string c = Path.Combine(d, "curl.exe");
                if (File.Exists(c)) return c;
            }
            catch { }
        }
        return null;
    }

    /// <summary>显式指定 --proxy 时清掉环境里的 NO_PROXY，否则 curl 会因 NO_PROXY 含 127.0.0.1 而绕过代理。</summary>
    private static void ClearNoProxy(ProcessStartInfo psi, bool proxySpecified)
    {
        if (!proxySpecified) return;
        try
        {
            psi.Environment.Remove("NO_PROXY");
            psi.Environment.Remove("no_proxy");
        }
        catch
        {
            // best-effort only
        }
    }

    private static string? CurlCapture(string exe, string args, int timeoutMs = 30000, bool proxySpecified = false)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            ClearNoProxy(psi, proxySpecified);
            using var p = Process.Start(psi);
            if (p == null) return null;
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(timeoutMs);
            return output;
        }
        catch
        {
            return null;
        }
    }

    private async Task<DownloadResult> DownloadFtpAsync(DownloadOptions o, string dir,
        IProgress<DownloadProgress>? progress, CancellationToken ct, Stopwatch sw)
    {
        string? curl = FindCurlExe();
        if (curl == null)
            return Fail("curl.exe not found (Windows 10/11 includes it)", sw.Elapsed.TotalSeconds, 1);

        // 解析 ftp://[user:pass@]host[:port]/path
        string url = o.Url;
        string cleanUrl = url;
        string user = o.AuthUser, pass = o.AuthPass;
        try
        {
            int schemeEnd = url.IndexOf("://", StringComparison.Ordinal);
            string scheme = url.Substring(0, schemeEnd);
            string rest = url.Substring(schemeEnd + 3);
            int slash = rest.IndexOf('/');
            string authority = slash >= 0 ? rest.Substring(0, slash) : rest;
            string tail = slash >= 0 ? rest.Substring(slash) : "/";
            int at = authority.LastIndexOf('@');
            if (at >= 0)
            {
                string info = authority.Substring(0, at);
                authority = authority.Substring(at + 1);
                int colon = info.IndexOf(':');
                if (colon >= 0)
                {
                    user = Uri.UnescapeDataString(info.Substring(0, colon));
                    pass = Uri.UnescapeDataString(info.Substring(colon + 1));
                }
                else user = Uri.UnescapeDataString(info);
            }
            cleanUrl = scheme + "://" + authority + tail;
        }
        catch
        {
            // keep raw url
        }
        bool hasUser = user.Length > 0;
        Note(o, "FTP: " + cleanUrl);

        string output;
        if (!string.IsNullOrWhiteSpace(o.OutputPath))
        {
            string requested = o.OutputPath.Trim();
            output = Path.IsPathRooted(requested) ? requested : Path.Combine(dir, requested);
            string parent = Path.GetDirectoryName(output) ?? dir;
            if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
            string n = CleanFileName(Path.GetFileName(output));
            if (n.Length == 0) n = "download";
            output = Path.Combine(parent, n);
        }
        else
        {
            string n = CleanFileName(Fmt.GuessName(cleanUrl));
            if (n.Length == 0) n = "download";
            output = Path.Combine(dir, n);
        }

        long localBytes = File.Exists(output) ? new FileInfo(output).Length : 0;
        if (o.Force && File.Exists(output))
        {
            try { File.Delete(output); } catch { }
            localBytes = 0;
        }
        else if (o.EnforceExistsConflict && !o.AutoRename && localBytes > 0)
        {
            // 需要先知道远端大小才能区分“续传”和“已下完”；SIZE 放到下面探测。
        }

        // SIZE：curl -I（FTP 的 HEAD 输出 Content-Length）
        long total = 0;
        {
            var args = new StringBuilder("-sS -I --connect-timeout 10 --max-time 30");
            if (!string.IsNullOrEmpty(o.Proxy)) args.Append(" --proxy \"").Append(o.Proxy).Append('"');
            if (hasUser) args.Append(" -u \"").Append(user).Append(':').Append(pass).Append('"');
            args.Append(" --url \"").Append(cleanUrl).Append('"');
            string? head = CurlCapture(curl, args.ToString(), proxySpecified: !string.IsNullOrEmpty(o.Proxy));
            if (!string.IsNullOrEmpty(head))
            {
                foreach (var line in head.Split('\n'))
                {
                    string l = line.Trim();
                    if (l.StartsWith("content-length:", StringComparison.OrdinalIgnoreCase))
                    {
                        long.TryParse(l.Substring(15).Trim(), out total);
                        break;
                    }
                }
            }
        }
        if (localBytes > 0 && total > 0 && localBytes >= total && !o.Force)
            return Fail("output file already exists (use --force to overwrite)", sw.Elapsed.TotalSeconds, 2);
        bool resume = localBytes > 0 && (total == 0 || localBytes < total);
        if (resume)
            Note(o, "Resume: from " + localBytes + " bytes");

        bool cancelled = false;
        int code = -1;
        string errText = "";
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var errFile = Path.Combine(Path.GetTempPath(), "lensing-curl-" + Environment.ProcessId + "-" + attempt + ".err");
            var args = new StringBuilder("-sS --fail --ftp-pasv --connect-timeout 15 --retry 2 --retry-delay 1");
            if (!string.IsNullOrEmpty(o.Proxy)) args.Append(" --proxy \"").Append(o.Proxy).Append('"');
            if (hasUser) args.Append(" -u \"").Append(user).Append(':').Append(pass).Append('"');
            if (resume) args.Append(" -C -");
            if (o.LimitBytesPerSec > 0) args.Append(" --limit-rate ").Append(o.LimitBytesPerSec);
            args.Append(" -o \"").Append(output).Append("\" --url \"").Append(cleanUrl).Append('"');

            Process? proc = null;
            try
            {
                var psi = new ProcessStartInfo(curl, args.ToString())
                {
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                };
                ClearNoProxy(psi, !string.IsNullOrEmpty(o.Proxy));
                proc = Process.Start(psi);
                if (proc == null) return Fail("cannot start curl", sw.Elapsed.TotalSeconds, 1);
                var errTask = proc.StandardError.ReadToEndAsync();
                _ = proc.StandardOutput.ReadToEndAsync();
                while (!proc.WaitForExit(100))
                {
                    long cur = File.Exists(output) ? new FileInfo(output).Length : 0;
                    progress?.Report(new DownloadProgress
                    {
                        Done = cur, Total = total > 0 ? total : 0, OutputPath = output
                    });
                    if (ct.IsCancellationRequested)
                    {
                        try { proc.Kill(true); } catch { }
                        cancelled = true;
                        break;
                    }
                }
                if (!cancelled)
                {
                    proc.WaitForExit();
                    code = proc.ExitCode;
                    errText = errTask.GetAwaiter().GetResult() ?? "";
                }
            }
            catch (Exception ex)
            {
                return Fail("cannot start curl: " + ex.Message, sw.Elapsed.TotalSeconds, 1);
            }
            finally
            {
                try { proc?.Dispose(); } catch { }
            }
            if (cancelled) break;
            if (code == 0) break;
            string low = errText.ToLowerInvariant();
            if (resume && (code == 33 || low.Contains("resume") || low.Contains("rest")))
            {
                try { if (File.Exists(output)) File.Delete(output); } catch { }
                resume = false;
                localBytes = 0;
                continue;
            }
            break;
        }

        if (cancelled)
            return new DownloadResult
            {
                Cancelled = true, ExitCode = 130, Error = "interrupted; re-run to resume",
                OutputPath = output, Seconds = sw.Elapsed.TotalSeconds
            };
        if (code != 0)
        {
            string msg = errText.Trim();
            return Fail("ftp failed (curl " + code + ")" + (msg.Length == 0 ? "" : ": " + msg),
                sw.Elapsed.TotalSeconds, 5);
        }
        long finalSize = File.Exists(output) ? new FileInfo(output).Length : 0;
        if (total > 0 && finalSize != total)
            return Fail("size mismatch: expected " + total + " bytes, got " + finalSize,
                sw.Elapsed.TotalSeconds, 5);
        progress?.Report(new DownloadProgress { Done = finalSize, Total = finalSize, OutputPath = output });
        string sha = HashFile(output, ct);
        return new DownloadResult
        {
            Ok = true, ExitCode = 0, OutputPath = output, Size = finalSize, Sha256 = sha,
            Seconds = sw.Elapsed.TotalSeconds
        };
    }
}
