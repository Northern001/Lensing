using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Lensing.App;

/// <summary>下载后处理（extract-audio / remux / transcode / archive / scan），与 C++ 版的语义一致。</summary>
public static class PostProcess
{
    public enum Kind { ExtractAudio, Remux, Transcode, Archive, Scan }
    public sealed record Step(Kind Kind, string Arg);

    public static bool TryParse(string spec, out Step step, out string error)
    {
        step = new Step(Kind.Archive, "");
        error = "";
        string s = (spec ?? "").Trim().ToLowerInvariant();
        string name = s, arg = "";
        int colon = s.IndexOf(':');
        if (colon >= 0)
        {
            name = s.Substring(0, colon).Trim();
            arg = s.Substring(colon + 1).Trim();
        }
        switch (name)
        {
            case "extract-audio":
                if (arg.Length > 0) { error = "extract-audio takes no argument"; return false; }
                step = new Step(Kind.ExtractAudio, "");
                return true;
            case "archive":
                if (arg.Length > 0) { error = "archive takes no argument"; return false; }
                step = new Step(Kind.Archive, "");
                return true;
            case "scan":
                if (arg.Length > 0) { error = "scan takes no argument"; return false; }
                step = new Step(Kind.Scan, "");
                return true;
            case "remux":
            case "transcode":
                if (arg != "mp4" && arg != "mkv")
                {
                    error = name + " expects mp4 or mkv (e.g. " + name + ":mkv)";
                    return false;
                }
                step = new Step(name == "remux" ? Kind.Remux : Kind.Transcode, arg);
                return true;
            default:
                error = "unknown post action: " + spec;
                return false;
        }
    }

    public static string Format(Step step) => step.Kind switch
    {
        Kind.ExtractAudio => "extract-audio",
        Kind.Remux => "remux:" + (step.Arg.Length == 0 ? "mp4" : step.Arg),
        Kind.Transcode => "transcode:" + (step.Arg.Length == 0 ? "mp4" : step.Arg),
        Kind.Archive => "archive",
        Kind.Scan => "scan",
        _ => ""
    };

    /// <summary>把 "a,b:c" 字符串解析成动作列表（无效项忽略）。</summary>
    public static List<Step> ParseList(string spec)
    {
        var list = new List<Step>();
        foreach (var raw in (spec ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (TryParse(raw, out var step, out _)) list.Add(step);
        }
        return list;
    }

    public static (List<string> Notes, List<string> Warnings) Run(IReadOnlyList<Step> steps,
        string inputPath, bool force)
    {
        var notes = new List<string>();
        var warnings = new List<string>();
        if (steps.Count == 0 || string.IsNullOrEmpty(inputPath)) return (notes, warnings);
        if (!File.Exists(inputPath))
        {
            warnings.Add("post: input file is missing");
            return (notes, warnings);
        }
        string dir = Path.GetDirectoryName(inputPath) ?? "";
        string stem = Path.GetFileNameWithoutExtension(inputPath);
        string inputFull = Path.GetFullPath(inputPath);

        foreach (var step in steps)
        {
            switch (step.Kind)
            {
                case Kind.ExtractAudio:
                {
                    string target = Path.Combine(dir, stem + ".m4a");
                    if (string.Equals(Path.GetFullPath(target), inputFull, StringComparison.OrdinalIgnoreCase))
                    {
                        warnings.Add("post extract-audio: input is already an audio file");
                        break;
                    }
                    if (File.Exists(target) && !force)
                    {
                        warnings.Add("post extract-audio skipped (exists): " + target);
                        break;
                    }
                    if (FfmpegRun(inputPath, target, "-vn -c:a copy") ||
                        FfmpegRun(inputPath, target, "-vn -c:a aac -b:a 192k"))
                        notes.Add("post: audio -> " + target);
                    else
                        warnings.Add("post extract-audio failed: ffmpeg failed");
                    break;
                }
                case Kind.Remux:
                case Kind.Transcode:
                {
                    bool remux = step.Kind == Kind.Remux;
                    string target = Path.Combine(dir, stem + (remux ? "." : ".transcoded.") + step.Arg);
                    if (File.Exists(target) && !force)
                    {
                        warnings.Add("post " + (remux ? "remux" : "transcode") + " skipped (exists): " + target);
                        break;
                    }
                    string args = remux
                        ? ("-map 0 -c copy" + (step.Arg == "mp4" ? " -movflags +faststart" : ""))
                        : "-c:v libx264 -preset medium -crf 23 -c:a aac -b:a 192k";
                    if (FfmpegRun(inputPath, target, args))
                        notes.Add("post: " + (remux ? "remuxed" : "transcoded") + " -> " + target +
                                  " (" + SizeText(target) + ")");
                    else
                        warnings.Add("post " + (remux ? "remux" : "transcode") + " failed: ffmpeg failed");
                    break;
                }
                case Kind.Archive:
                {
                    string zip = inputPath + ".zip";
                    if (MakeZip(inputPath, zip, force, out string err))
                        notes.Add("post: archived -> " + zip + " (" + SizeText(zip) + ")");
                    else
                        warnings.Add("post archive failed: " + err);
                    break;
                }
                case Kind.Scan:
                {
                    string? mp = FindMpCmdRun();
                    if (mp == null)
                    {
                        warnings.Add("post scan skipped: Windows Defender command line not found");
                        break;
                    }
                    var (started, code, err) = RunCapture(mp,
                        new[] { "-Scan", "-ScanType", "3", "-DisableRemediation", "-File", inputFull }, 600000);
                    if (!started) warnings.Add("post scan failed: " + err);
                    else if (code == 0) notes.Add("post: scan clean");
                    else if (code == 2) warnings.Add("post: threats found (exit 2)");
                    else warnings.Add("post scan finished with exit " + code);
                    break;
                }
            }
        }
        return (notes, warnings);
    }

    private static string SizeText(string path)
    {
        try { return Fmt.Bytes(new FileInfo(path).Length); }
        catch { return ""; }
    }

    private static (bool Started, int Code, string Error) RunCapture(string exe, IEnumerable<string> args, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return (false, -1, "cannot start process");
            _ = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch { }
                return (false, -1, "timeout");
            }
            return (true, p.ExitCode, "");
        }
        catch (Exception ex)
        {
            return (false, -1, ex.Message);
        }
    }

    private static bool FfmpegRun(string input, string output, string args)
    {
        string? ffmpeg = DownloadEngine.FindFfmpeg();
        if (ffmpeg == null) return false;
        var list = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-i", input };
        list.AddRange(args.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        list.Add(output);
        var (started, code, _) = RunCapture(ffmpeg, list, 1800000);
        try
        {
            return started && code == 0 && File.Exists(output) && new FileInfo(output).Length > 0;
        }
        catch { return false; }
    }

    private static bool MakeZip(string input, string zip, bool force, out string err)
    {
        err = "";
        if (File.Exists(zip) && !force)
        {
            err = "zip exists (use --force to overwrite)";
            return false;
        }
        try { if (File.Exists(zip)) File.Delete(zip); } catch { }
        string? tar = null;
        try
        {
            string sysTar = Path.Combine(Environment.SystemDirectory, "tar.exe");
            if (File.Exists(sysTar)) tar = sysTar;
        }
        catch { }
        // LENSING_NO_TAR=1 可跳过外部 tar 直接使用内置 .NET 压缩（也用于测试覆盖兜底分支）。
        if (tar != null && Environment.GetEnvironmentVariable("LENSING_NO_TAR") != "1")
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(input)) ?? "";
            string name = Path.GetFileName(input);
            var (started, code, e) = RunCapture(tar,
                new[] { "-a", "-c", "-f", Path.GetFullPath(zip), "-C", dir, name }, 60000);
            if (started && code == 0 && File.Exists(zip) && new FileInfo(zip).Length > 0) return true;
            err = started ? ("tar exit " + code) : e;
        }
        // Fallback: System.IO.Compression — 只压输入文件这一个条目，绝不把同目录其它文件打进 zip。
        string zipFull = Path.GetFullPath(zip);
        try
        {
            using (var archive = ZipFile.Open(zipFull, ZipArchiveMode.Create))
                archive.CreateEntryFromFile(Path.GetFullPath(input), Path.GetFileName(input),
                    CompressionLevel.Optimal);
            if (File.Exists(zipFull) && new FileInfo(zipFull).Length > 0) return true;
        }
        catch (Exception ex)
        {
            err = ex.Message;
            try { if (File.Exists(zipFull)) File.Delete(zipFull); } catch { }
        }
        return false;
    }

    private static string? FindMpCmdRun()
    {
        try
        {
            string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string platform = Path.Combine(programData, "Microsoft", "Windows Defender", "Platform");
            if (Directory.Exists(platform))
            {
                foreach (var d in Directory.GetDirectories(platform).OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    string exe = Path.Combine(d, "MpCmdRun.exe");
                    if (File.Exists(exe)) return exe;
                }
            }
        }
        catch { }
        try
        {
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string legacy = Path.Combine(pf, "Windows Defender", "MpCmdRun.exe");
            if (File.Exists(legacy)) return legacy;
        }
        catch { }
        return null;
    }
}
