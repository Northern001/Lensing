using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Lensing.App;

public sealed class ResolvedFile
{
    public string Url { get; set; } = "";
    public string FileName { get; set; } = "";
    public long Size { get; set; }
    public string Referer { get; set; } = "";
    public string Cookie { get; set; } = "";
    public string UserAgent { get; set; } = "";
    public string AudioUrl { get; set; } = "";
    /// <summary>服务商内部标记（如阿里云盘待转存文件），下载前再换直链。</summary>
    public string Pending { get; set; } = "";
    /// <summary>下载完成后要清理的转存副本（如 aliyun|drive|file）。</summary>
    public string Cleanup { get; set; } = "";
}

public sealed class ResolveResult
{
    public bool Handled { get; set; }
    public string Error { get; set; } = "";
    public string Note { get; set; } = "";
    public List<ResolvedFile> Files { get; } = new();
}

public sealed class CloudEntry
{
    public bool IsDir { get; set; }
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public string Modified { get; set; } = "";
}

/// <summary>
/// Runs an external netdisk resolver plugin (protocol v1): the plugin gets a
/// JSON input file path as its only argument and prints OK / UNHANDLED / ERROR
/// plus TAB-separated FILE lines on stdout. The same protocol the CLI uses.
/// </summary>
public static class Resolver
{
    private const int MaxFiles = 500;
    private const int MaxOutputBytes = 4 * 1024 * 1024;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(120);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint SearchPathW(string? path, string fileName, string? extension,
        uint bufferLength, StringBuilder buffer, IntPtr filePart);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int numArgs);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr handle);

    public static string Quote(string path) => "\"" + path.Replace("\"", "\\\"") + "\"";

    public static string DefaultCommand()
    {
        string dir = CoreEnv.AppDir;
        string exe = Path.Combine(dir, "resolvers", "resolve.exe");
        if (File.Exists(exe)) return Quote(exe);
        string py = Path.Combine(dir, "resolvers", "resolve.py");
        if (!File.Exists(py)) return "";
        if (OnPath("py.exe")) return "py -3 " + Quote(py);
        if (OnPath("python.exe")) return "python " + Quote(py);
        return "";
    }

    /// <summary>ini 里配置的命令，否则自动查找程序目录下的 resolvers。</summary>
    public static string Command()
    {
        string configured = (CoreEnv.Config.Resolver ?? "").Trim();
        return configured.Length > 0 ? configured : DefaultCommand();
    }

    internal static bool OnPath(string exe)
    {
        try
        {
            var buffer = new StringBuilder(1024);
            uint n = SearchPathW(null, exe, null, (uint)buffer.Capacity, buffer, IntPtr.Zero);
            return n > 0 && n < buffer.Capacity;
        }
        catch
        {
            return false;
        }
    }

    public static Task<ResolveResult> RunAsync(string url, string cookie, string password,
        string command, CancellationToken ct, bool useProxy = true)
    {
        return RunCoreAsync(command, new Dictionary<string, object?>
        {
            ["url"] = url,
            ["cookie"] = cookie,
            ["password"] = password,
            ["userAgent"] = "Lensing/" + CoreEnv.Version
        }, ct, useProxy);
    }

    /// <summary>网盘为“待转存”文件换出真正的下载直链（目前用于阿里云盘）。</summary>
    public static Task<ResolveResult> RunDirectAsync(string command, string pending, string cleanup,
        string fileName, long size, string cookie, CancellationToken ct)
    {
        return RunCoreAsync(command, new Dictionary<string, object?>
        {
            ["op"] = "direct",
            ["pending"] = pending,
            ["cleanup"] = cleanup,
            ["name"] = fileName,
            ["size"] = size,
            ["cookie"] = cookie,
            ["userAgent"] = "Lensing/" + CoreEnv.Version
        }, ct, true);
    }

    /// <summary>云盘文件管理：列目录 / 删除 / 取直链（由解析器 op=cloud_* 实现）。</summary>
    private static async Task<(string Output, string Error)> RunRawAsync(string command, object request, CancellationToken ct)
    {
        string cmd = (command ?? "").Trim();
        if (cmd.Length == 0) return ("", "未配置网盘解析器");
        var argv = SplitCommandLine(cmd);
        if (argv.Count == 0 || string.IsNullOrWhiteSpace(argv[0])) return ("", "解析器命令为空");
        string input = Path.Combine(Path.GetTempPath(),
            "Lensing-resolve-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            string payload = JsonSerializer.Serialize(request,
                new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(input, payload, new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            AppLog.Warn("resolver", "write input: " + ex.Message, ex);
            return ("", "无法写入解析器输入文件：" + ex.Message);
        }
        try
        {
            return (await RunProcessAsync(argv, input, ct, true), "");
        }
        catch (ResolverException ex)
        {
            return ("", ex.Message);
        }
        finally
        {
            try { File.Delete(input); } catch { }
        }
    }

    public static async Task<(bool Ok, string Error, List<CloudEntry> Entries)> CloudListAsync(
        string command, string service, string parent, string cookie, CancellationToken ct)
    {
        var (output, error) = await RunRawAsync(command, new Dictionary<string, object?>
        {
            ["op"] = "cloud_list",
            ["service"] = service,
            ["parent"] = parent,
            ["cookie"] = cookie,
            ["userAgent"] = "Lensing/" + CoreEnv.Version
        }, ct);
        if (error.Length > 0) return (false, error, new List<CloudEntry>());
        return ParseCloudEntries(output);
    }

    public static async Task<(bool Ok, string Error, List<CloudEntry> Entries)> CloudTrashListAsync(
        string command, string service, string cookie, CancellationToken ct)
    {
        var (output, error) = await RunRawAsync(command, new Dictionary<string, object?>
        {
            ["op"] = "cloud_trash_list",
            ["service"] = service,
            ["cookie"] = cookie,
            ["userAgent"] = "Lensing/" + CoreEnv.Version
        }, ct);
        if (error.Length > 0) return (false, error, new List<CloudEntry>());
        return ParseCloudEntries(output);
    }

    private static (bool Ok, string Error, List<CloudEntry> Entries) ParseCloudEntries(string output)
    {
        var entries = new List<CloudEntry>();
        bool ok = false;
        foreach (var raw in output.Split('\n'))
        {
            string line = TrimLine(raw);
            if (line.Length == 0) continue;
            var fields = line.Split('\t');
            if (fields.Length == 0) continue;
            if (fields[0] == "OK") { ok = true; continue; }
            if (fields[0].StartsWith("ERROR", StringComparison.Ordinal))
                return (false, TrimLine(line.Substring(5)), entries);
            if (fields[0] == "CDIR" && fields.Length >= 3)
            {
                entries.Add(new CloudEntry
                {
                    IsDir = true, Id = fields[1], Name = fields[2],
                    Modified = fields.Length > 3 ? fields[3] : ""
                });
            }
            else if (fields[0] == "CFILE" && fields.Length >= 3)
            {
                long size = 0;
                if (fields.Length > 3)
                    long.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out size);
                entries.Add(new CloudEntry
                {
                    IsDir = false, Id = fields[1], Name = fields[2], Size = size,
                    Modified = fields.Length > 4 ? fields[4] : ""
                });
            }
        }
        if (!ok) return (false, "解析器没有返回 OK", entries);
        return (true, "", entries);
    }

    /// <summary>回收站能力：能否恢复、能否彻底删除/清空。</summary>
    public static async Task<(bool Ok, string Error, bool CanRestore, bool CanDelete)> CloudTrashCapsAsync(
        string command, string service, string cookie, CancellationToken ct)
    {
        var (output, error) = await RunRawAsync(command, new Dictionary<string, object?>
        {
            ["op"] = "cloud_trash_caps",
            ["service"] = service,
            ["cookie"] = cookie,
            ["userAgent"] = "Lensing/" + CoreEnv.Version
        }, ct);
        if (error.Length > 0) return (false, error, false, false);
        bool ok = false, canRestore = false, canDelete = false;
        foreach (var raw in output.Split('\n'))
        {
            string line = TrimLine(raw);
            if (line.StartsWith("ERROR", StringComparison.Ordinal))
                return (false, TrimLine(line.Substring(5)), false, false);
            if (line == "OK") { ok = true; continue; }
            var fields = line.Split('\t');
            if (fields.Length >= 3 && fields[0] == "CAPS")
            {
                canRestore = fields[1] == "1";
                canDelete = fields[2] == "1";
            }
        }
        return ok ? (true, "", canRestore, canDelete) : (false, "解析器没有返回 OK", false, false);
    }

    public static Task<(bool Ok, string Error)> CloudDeleteAsync(
        string command, string service, IReadOnlyList<string> ids, string cookie, CancellationToken ct)
        => CloudCommandAsync(command, service, "cloud_delete", ids, cookie, ct);

    public static Task<(bool Ok, string Error)> CloudTrashRestoreAsync(
        string command, string service, IReadOnlyList<string> ids, string cookie, CancellationToken ct)
        => CloudCommandAsync(command, service, "cloud_trash_restore", ids, cookie, ct);

    public static Task<(bool Ok, string Error)> CloudTrashDeleteAsync(
        string command, string service, IReadOnlyList<string> ids, string cookie, CancellationToken ct)
        => CloudCommandAsync(command, service, "cloud_trash_delete", ids, cookie, ct);

    public static Task<(bool Ok, string Error)> CloudTrashEmptyAsync(
        string command, string service, string cookie, CancellationToken ct)
        => CloudCommandAsync(command, service, "cloud_trash_empty", null, cookie, ct);

    private static async Task<(bool Ok, string Error)> CloudCommandAsync(
        string command, string service, string op, IReadOnlyList<string>? ids, string cookie, CancellationToken ct)
    {
        var request = new Dictionary<string, object?>
        {
            ["op"] = op,
            ["service"] = service,
            ["cookie"] = cookie,
            ["userAgent"] = "Lensing/" + CoreEnv.Version
        };
        if (ids != null) request["ids"] = ids.ToArray();
        var (output, error) = await RunRawAsync(command, request, ct);
        if (error.Length > 0) return (false, error);
        foreach (var raw in output.Split('\n'))
        {
            string line = TrimLine(raw);
            if (line.StartsWith("ERROR", StringComparison.Ordinal))
                return (false, TrimLine(line.Substring(5)));
        }
        return output.Contains("OK", StringComparison.Ordinal) ? (true, "") : (false, "解析器没有返回 OK");
    }

    public static Task<ResolveResult> CloudDirectAsync(string command, string service, string id,
        string name, long size, string cookie, CancellationToken ct)
    {
        return RunCoreAsync(command, new Dictionary<string, object?>
        {
            ["op"] = "cloud_direct",
            ["service"] = service,
            ["id"] = id,
            ["name"] = name,
            ["size"] = size,
            ["cookie"] = cookie,
            ["userAgent"] = "Lensing/" + CoreEnv.Version
        }, ct, true);
    }

    /// <summary>删除下载完成后不再需要的转存副本；失败不影响任务状态。</summary>
    public static Task<ResolveResult> RunCleanupAsync(string command, string cleanup, string cookie)
    {
        return RunCoreAsync(command, new Dictionary<string, object?>
        {
            ["op"] = "cleanup",
            ["cleanup"] = cleanup,
            ["cookie"] = cookie,
            ["userAgent"] = "Lensing/" + CoreEnv.Version
        }, CancellationToken.None, true);
    }

    private static async Task<ResolveResult> RunCoreAsync(string command, object request,
        CancellationToken ct, bool useProxy)
    {
        var result = new ResolveResult();
        string cmd = (command ?? "").Trim();
        if (cmd.Length == 0)
        {
            result.Error = "未配置网盘解析器";
            return result;
        }

        var argv = SplitCommandLine(cmd);
        if (argv.Count == 0 || string.IsNullOrWhiteSpace(argv[0]))
        {
            result.Error = "解析器命令为空";
            return result;
        }

        string input = Path.Combine(Path.GetTempPath(),
            "Lensing-resolve-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            string payload = JsonSerializer.Serialize(request,
                new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(input, payload, new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            AppLog.Warn("resolver", "write input: " + ex.Message, ex);
            result.Error = "无法写入解析器输入文件：" + ex.Message;
            return result;
        }

        string output;
        try
        {
            output = await RunProcessAsync(argv, input, ct, useProxy);
        }
        catch (ResolverException ex)
        {
            result.Error = ex.Message;
            return result;
        }
        finally
        {
            try { File.Delete(input); } catch { }
        }

        Parse(output, result);
        return result;
    }

    // ---- 常驻解析器进程：resolve.py --worker，省去每次请求重启 Python 的 0.2 秒 ----
    private static readonly SemaphoreSlim WorkerGate = new(1, 1);
    private static Process? _workerProcess;
    private static StreamWriter? _workerInput;
    private static StreamReader? _workerOutput;
    private static string _workerKey = "";
    private const string WorkerEndMarker = "@@LENSING-END@@";

    static Resolver()
    {
        try { AppDomain.CurrentDomain.ProcessExit += (_, _) => KillWorker(); } catch { }
    }

    private static bool CanUseWorker(List<string> argv)
    {
        if (argv.Count < 2) return false;
        string exe = Path.GetFileNameWithoutExtension(argv[0]).ToLowerInvariant();
        if (exe != "py" && exe != "python" && exe != "python3" && exe != "pythonw") return false;
        return argv[argv.Count - 1].EndsWith("resolve.py", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string> RunProcessAsync(List<string> argv, string input, CancellationToken ct, bool useProxy)
    {
        string proxy = useProxy ? (CoreEnv.Config.Proxy ?? "").Trim() : "";
        if (CanUseWorker(argv))
        {
            string? workerResult;
            try
            {
                workerResult = await TryRunInWorkerAsync(argv, input, proxy, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (ct.IsCancellationRequested) throw new ResolverException("已取消");
                workerResult = null;
            }
            if (workerResult != null) return workerResult;
        }
        return await ExecuteAsync(argv, input, ct, useProxy).ConfigureAwait(false);
    }

    private static async Task<string?> TryRunInWorkerAsync(List<string> argv, string input, string proxy, CancellationToken ct)
    {
        string key = string.Join("\u0001", argv) + "\u0001" + CoreEnv.AppDir + "\u0001" + proxy;
        await WorkerGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_workerProcess == null || _workerProcess.HasExited || _workerKey != key)
                StartWorker(argv, key, proxy);
            try
            {
                await _workerInput!.WriteLineAsync(input).ConfigureAwait(false);
                await _workerInput.FlushAsync().ConfigureAwait(false);
            }
            catch
            {
                KillWorker();
                return null;
            }
            var sb = new StringBuilder();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Timeout);
            try
            {
                while (true)
                {
                    string? line = await _workerOutput!.ReadLineAsync(cts.Token).ConfigureAwait(false);
                    if (line == null)
                    {
                        // 常驻进程中途退出：返回 null 让调用方回退到一次性进程再试一次。
                        KillWorker();
                        return null;
                    }
                    if (line == WorkerEndMarker) break;
                    sb.Append(line).Append('\n');
                    if (sb.Length > MaxOutputBytes)
                    {
                        KillWorker();
                        throw new ResolverException("解析器输出过大（>4 MiB）");
                    }
                }
                return sb.ToString();
            }
            catch (OperationCanceledException)
            {
                KillWorker();
                if (ct.IsCancellationRequested) throw new ResolverException("已取消");
                throw new ResolverException("解析器超时（120 秒）");
            }
        }
        finally
        {
            WorkerGate.Release();
        }
    }

    private static void ApplyProxyEnv(ProcessStartInfo psi, string proxy)
    {
        if (proxy.Length > 0)
        {
            psi.Environment["HTTP_PROXY"] = proxy;
            psi.Environment["HTTPS_PROXY"] = proxy;
            psi.Environment["LENSING_PROXY"] = proxy;
        }
    }

    private static void StartWorker(List<string> argv, string key, string proxy)
    {
        KillWorker();
        var psi = new ProcessStartInfo
        {
            FileName = argv[0],
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = CoreEnv.AppDir
        };
        for (int i = 1; i < argv.Count; i++) psi.ArgumentList.Add(argv[i]);
        psi.ArgumentList.Add("--worker");
        ApplyProxyEnv(psi, proxy);
        Process? proc;
        try
        {
            proc = Process.Start(psi);
        }
        catch (Exception ex)
        {
            AppLog.Error("resolver", "start failed: " + ex.Message, ex);
            throw new ResolverException("解析器启动失败：" + ex.Message);
        }
        if (proc == null) throw new ResolverException("解析器启动失败");
        _ = DrainAsync(proc);
        _workerProcess = proc;
        _workerInput = proc.StandardInput;
        _workerOutput = proc.StandardOutput;
        _workerKey = key;
    }

    private static void KillWorker()
    {
        var proc = _workerProcess;
        _workerProcess = null;
        _workerInput = null;
        _workerOutput = null;
        _workerKey = "";
        if (proc == null) return;
        try { if (!proc.HasExited) proc.Kill(true); } catch { }
        try { proc.Dispose(); } catch { }
    }

    private static async Task<string> ExecuteAsync(List<string> argv, string input, CancellationToken ct, bool useProxy)
    {
        var psi = new ProcessStartInfo
        {
            FileName = argv[0],
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            WorkingDirectory = CoreEnv.AppDir
        };
        for (int i = 1; i < argv.Count; i++) psi.ArgumentList.Add(argv[i]);
        psi.ArgumentList.Add(input);

        ApplyProxyEnv(psi, useProxy ? (CoreEnv.Config.Proxy ?? "").Trim() : "");

        Process process;
        try
        {
            process = Process.Start(psi) ?? throw new ResolverException("解析器启动失败");
        }
        catch (Exception ex) when (ex is not ResolverException)
        {
            AppLog.Error("resolver", "start failed: " + ex.Message, ex);
            throw new ResolverException("解析器启动失败：" + ex.Message);
        }

        using (process)
        {
            try { process.StandardInput.Close(); } catch { }
            // stderr is diagnostic noise; drain it so the child never blocks.
            _ = DrainAsync(process);

            var sb = new StringBuilder();
            var buffer = new char[8192];
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Timeout);
            try
            {
                while (true)
                {
                    int n = await process.StandardOutput.ReadAsync(buffer.AsMemory(0, buffer.Length), cts.Token);
                    if (n <= 0) break;
                    sb.Append(buffer, 0, n);
                    if (sb.Length > MaxOutputBytes)
                    {
                        try { process.Kill(true); } catch { }
                        throw new ResolverException("解析器输出过大（>4 MiB）");
                    }
                }
                await process.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(true); } catch { }
                if (ct.IsCancellationRequested) throw new ResolverException("已取消");
                throw new ResolverException("解析器超时（120 秒）");
            }
            return sb.ToString();
        }
    }

    private static async Task DrainAsync(Process process)
    {
        try { await process.StandardError.BaseStream.CopyToAsync(Stream.Null); }
        catch { }
    }

    private static void Parse(string output, ResolveResult result)
    {
        var lines = output.Split('\n');
        int first = 0;
        while (first < lines.Length && TrimLine(lines[first]).Length == 0) first++;
        if (first >= lines.Length)
        {
            result.Error = "解析器没有输出";
            return;
        }

        string head = TrimLine(lines[first]).TrimStart('\uFEFF');
        if (head == "UNHANDLED")
        {
            result.Handled = false;
            return;
        }
        if (head.StartsWith("ERROR", StringComparison.Ordinal))
        {
            string message = TrimLine(head.Substring(5));
            result.Error = message.Length > 0 ? message : "解析器返回错误";
            return;
        }
        if (head != "OK")
        {
            result.Error = "解析器协议错误：" + head;
            return;
        }

        result.Handled = true;
        for (int i = first + 1; i < lines.Length; i++)
        {
            string line = TrimLine(lines[i]);
            if (line.Length == 0) continue;
            var fields = line.Split('\t');
            if (fields.Length == 0) continue;

            if (fields[0] == "NOTE")
            {
                if (fields.Length >= 2) result.Note = fields[1];
                continue;
            }
            if (fields[0] != "FILE") continue;

            if (result.Files.Count >= MaxFiles)
            {
                result.Error = "解析器返回文件过多（>500）";
                result.Files.Clear();
                return;
            }

            string fileUrl = fields.Length > 1 ? fields[1] : "";
            string pending = fields.Length > 8 ? fields[8] : "";
            if (fileUrl.Length == 0 && pending.Length == 0)
            {
                result.Error = "FILE 行缺少 URL";
                result.Files.Clear();
                return;
            }
            // The managed engine only handles http(s); an FTP direct link from
            // a resolver is a plugin/engine mismatch we should surface clearly.
            // Pending files carry their real URL later and may use a share page
            // as a placeholder.
            if (fileUrl.Length > 0 && pending.Length == 0 && !DownloadEngine.IsHttp(fileUrl))
            {
                result.Error = "解析器返回了不支持的 URL（GUI 仅支持 http/https）：" + fileUrl;
                result.Files.Clear();
                return;
            }

            var file = new ResolvedFile { Url = fileUrl, Pending = pending };
            if (fields.Length > 2) file.FileName = fields[2];
            if (fields.Length > 3 && fields[3].Length > 0 &&
                long.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out var size))
                file.Size = size;
            if (fields.Length > 4) file.Referer = fields[4];
            if (fields.Length > 5) file.Cookie = fields[5];
            if (fields.Length > 6) file.UserAgent = fields[6];
            if (fields.Length > 7) file.AudioUrl = fields[7];
            if (fields.Length > 9) file.Cleanup = fields[9];
            result.Files.Add(file);
        }

        if (result.Files.Count == 0)
            result.Error = "解析器没有返回文件";
    }

    private static string TrimLine(string s) => s.Trim('\r', ' ', '\t');

    internal static List<string> SplitCommandLine(string command)
    {
        var list = new List<string>();
        IntPtr ptr = CommandLineToArgvW(command, out int count);
        if (ptr == IntPtr.Zero) return list;
        try
        {
            for (int i = 0; i < count; i++)
            {
                IntPtr item = Marshal.ReadIntPtr(ptr, i * IntPtr.Size);
                list.Add(Marshal.PtrToStringUni(item) ?? "");
            }
        }
        finally
        {
            LocalFree(ptr);
        }
        return list;
    }

    private sealed class ResolverException : Exception
    {
        public ResolverException(string message) : base(message) { }
    }
}
