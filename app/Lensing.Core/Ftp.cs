using System.Diagnostics;
using System.IO;
using System.Text;

namespace Lensing.App;

// FTP/FTPS：和 C++ 版一样交给 Windows 自带的 curl.exe（Schannel），支持续传（REST）与代理（含 socks5://）。
public sealed partial class DownloadEngine
{
    private static string? FindCurlExe()
    {
        string? envCurl = Environment.GetEnvironmentVariable("LENSING_CURL");
        if (!string.IsNullOrWhiteSpace(envCurl) && File.Exists(envCurl.Trim().Trim('"')))
            return envCurl.Trim().Trim('"');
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

    /// <summary>生成传给 curl -K -（stdin）的 user 配置：密码不进命令行 argv；转义反斜杠/双引号并剥离 CR/LF 防配置指令注入。</summary>
    internal static string BuildCurlUserConfig(string user, string pass)
    {
        static string Esc(string s)
        {
            var sb = new StringBuilder(s.Length + 8);
            foreach (char c in s)
            {
                if (c == '\r' || c == '\n') continue;
                if (c == '\\' || c == '"') sb.Append('\\');
                sb.Append(c);
            }
            return sb.ToString();
        }
        return "user = \"" + Esc(user) + ":" + Esc(pass) + "\"\n";
    }

    private static string? CurlCaptureArgs(string exe, List<string> args, string stdinText,
        int timeoutMs = 30000, bool proxySpecified = false)
    {
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            ClearNoProxy(psi, proxySpecified);
            using var p = Process.Start(psi);
            if (p == null) return null;
            p.StandardInput.Write(stdinText);
            p.StandardInput.Close();
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch { }
                return null;
            }
            string output = outTask.GetAwaiter().GetResult();
            _ = errTask.GetAwaiter().GetResult();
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

        string authConfig = hasUser ? BuildCurlUserConfig(user, pass) : "";

        // SIZE：curl -I（FTP 的 HEAD 输出 Content-Length），凭据走 stdin -K - 不出现在命令行。
        long total = 0;
        {
            var headArgs = new List<string> { "-sS", "-I", "-K", "-", "--connect-timeout", "10", "--max-time", "30" };
            if (!string.IsNullOrEmpty(o.Proxy)) { headArgs.Add("--proxy"); headArgs.Add(o.Proxy); }
            headArgs.Add("--url"); headArgs.Add(cleanUrl);
            string? head = CurlCaptureArgs(curl, headArgs, authConfig, proxySpecified: !string.IsNullOrEmpty(o.Proxy));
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
            var dlArgs = new List<string>
            {
                "-sS", "--fail", "--ftp-pasv", "-K", "-",
                "--connect-timeout", "15", "--retry", "2", "--retry-delay", "1"
            };
            if (!string.IsNullOrEmpty(o.Proxy)) { dlArgs.Add("--proxy"); dlArgs.Add(o.Proxy); }
            if (resume) { dlArgs.Add("-C"); dlArgs.Add(localBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
            if (o.LimitBytesPerSec > 0) { dlArgs.Add("--limit-rate"); dlArgs.Add(o.LimitBytesPerSec.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
            dlArgs.Add("-o"); dlArgs.Add(output);
            dlArgs.Add("--url"); dlArgs.Add(cleanUrl);

            Process? proc = null;
            try
            {
                var psi = new ProcessStartInfo(curl)
                {
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                };
                foreach (var a in dlArgs) psi.ArgumentList.Add(a);
                ClearNoProxy(psi, !string.IsNullOrEmpty(o.Proxy));
                proc = Process.Start(psi);
                if (proc == null) return Fail("cannot start curl", sw.Elapsed.TotalSeconds, 1);
                proc.StandardInput.Write(authConfig);
                proc.StandardInput.Close();
                var errTask = proc.StandardError.ReadToEndAsync();
                _ = proc.StandardOutput.ReadToEndAsync();
                long startLen = File.Exists(output) ? new FileInfo(output).Length : 0;
                var attClock = Stopwatch.StartNew();
                while (!proc.WaitForExit(100))
                {
                    long cur = File.Exists(output) ? new FileInfo(output).Length : 0;
                    double speed = Math.Max(0, (cur - startLen) / Math.Max(0.05, attClock.Elapsed.TotalSeconds));
                    TimeSpan eta = speed > 1 && total > cur ? TimeSpan.FromSeconds((total - cur) / speed) : TimeSpan.Zero;
                    progress?.Report(new DownloadProgress
                    {
                        Done = cur, Total = total > 0 ? total : 0, Speed = speed, Eta = eta,
                        Fraction = total > 0 ? Math.Clamp((double)cur / total, 0, 1) : null,
                        OutputPath = output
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
