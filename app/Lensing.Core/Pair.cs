using System.Diagnostics;
using System.IO;

namespace Lensing.App;

public sealed partial class DownloadEngine
{
    private sealed class DelegateProgress : IProgress<DownloadProgress>
    {
        private readonly Action<DownloadProgress> _sink;
        public DelegateProgress(Action<DownloadProgress> sink) => _sink = sink;
        public void Report(DownloadProgress value) => _sink(value);
    }

    private static string PairUrlExt(string url, string defaultExt)
    {
        try
        {
            string ext = Path.GetExtension(new Uri(url).AbsolutePath).ToLowerInvariant();
            return ext is ".mp4" or ".m4s" or ".webm" or ".mkv" or ".mov" or ".m4v" or ".m4a" or ".opus" or ".ogg" or ".mp3" or ".aac"
                ? ext : defaultExt;
        }
        catch { return defaultExt; }
    }

    private static string PairRealVideoExt(string sourceUrl) => PairUrlExt(sourceUrl, ".m4s") switch
    {
        ".webm" => ".webm",
        ".mkv" => ".mkv",
        ".mov" => ".mov",
        _ => ".mp4"
    };

    private static string PairFingerprint(DownloadOptions o)
    {
        static string PathOf(string u) => Uri.TryCreate(u, UriKind.Absolute, out var x) ? x.AbsolutePath : u;
        string raw = PathOf(o.Url) + "\n" + PathOf(o.AudioUrl);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(raw)));
    }

    private static (long Size, string Sha)? PairReadDone(string donePath, string trackPath)
    {
        try
        {
            if (!File.Exists(donePath) || !File.Exists(trackPath)) return null;
            string line = File.ReadAllText(donePath).Trim();
            int sp = line.IndexOf(' ');
            if (sp <= 0) return null;
            if (!long.TryParse(line.Substring(0, sp), out long size) || size <= 0) return null;
            string sha = line.Substring(sp + 1).Trim();
            long actual = new FileInfo(trackPath).Length;
            if (actual != size) return null;
            return (size, sha);
        }
        catch { return null; }
    }

    private static void PairWriteDone(string donePath, long size, string sha)
    {
        try { File.WriteAllText(donePath, size.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + sha); } catch { }
    }

    private async Task<DownloadResult> DownloadPairAsync(DownloadOptions o, string dir,
        IProgress<DownloadProgress>? progress, CancellationToken ct, Stopwatch sw)
    {
        string initialOutput = ReservePairOutput(o, dir);
        string output = initialOutput;
        string sidecarDir = initialOutput + ".lensing-pair";
        string muxTmp = initialOutput + ".muxing.mp4";
        bool completedOk = false;
        try
        {
            string indexPath = Path.Combine(sidecarDir, "index.txt");
            string fingerprint = PairFingerprint(o);
            bool cacheMatches = false;
            if (!o.Force && File.Exists(indexPath))
            {
                try { cacheMatches = File.ReadAllText(indexPath) == fingerprint; } catch { cacheMatches = false; }
            }
            if (!cacheMatches)
            {
                if (Directory.Exists(sidecarDir)) Directory.Delete(sidecarDir, true);
                Directory.CreateDirectory(sidecarDir);
                File.WriteAllText(indexPath, fingerprint);
            }
            TryDeleteQuiet(muxTmp);

            var videoProgress = new DelegateProgress(p =>
            {
                progress?.Report(new DownloadProgress
                {
                    Done = p.Done, Total = 0, Speed = p.Speed, Eta = TimeSpan.Zero,
                    Fraction = p.Total > 0 ? 0.5 * p.Done / p.Total : null,
                    Note = "视频轨", OutputPath = initialOutput
                });
            });
            var audioProgress = new DelegateProgress(p =>
            {
                progress?.Report(new DownloadProgress
                {
                    Done = p.Done, Total = 0, Speed = p.Speed, Eta = TimeSpan.Zero,
                    Fraction = p.Total > 0 ? 0.5 + 0.45 * p.Done / p.Total : null,
                    Note = "音频轨", OutputPath = initialOutput
                });
            });

            string videoTrack = Path.Combine(sidecarDir, "video" + PairUrlExt(o.Url, ".m4s"));
            string audioTrack = Path.Combine(sidecarDir, "audio" + PairUrlExt(o.AudioUrl, ".m4a"));

            string vPath, aPath, vSha;
            long vSize;
            var vDone = PairReadDone(videoTrack + ".done", videoTrack);
            if (vDone != null)
            {
                vPath = videoTrack; vSize = vDone.Value.Size; vSha = vDone.Value.Sha;
            }
            else
            {
                TryDeleteQuiet(videoTrack); TryDeleteQuiet(videoTrack + ".done");
                DownloadOptions videoOpt = Clone(o);
                videoOpt.AudioUrl = "";
                videoOpt.OutputPath = videoTrack;
                videoOpt.Dir = sidecarDir;
                videoOpt.Force = false;
                videoOpt.ResumeOutput = true;
                videoOpt.EnforceExistsConflict = false;
                var video = await DownloadAsync(videoOpt, videoProgress, ct);
                if (!video.Ok) return video;
                vPath = video.OutputPath; vSize = video.Size; vSha = video.Sha256;
                PairWriteDone(vPath + ".done", vSize, vSha);
            }
            if (vSize < 4096)
            {
                TryDeleteQuiet(vPath); TryDeleteQuiet(vPath + ".done");
                return new DownloadResult
                {
                    Ok = false, ExitCode = 1,
                    Error = "视频轨文件异常（只有 " + vSize + " 字节，可能不是视频）；请刷新页面后重试",
                    Seconds = sw.Elapsed.TotalSeconds
                };
            }

            var aDone = PairReadDone(audioTrack + ".done", audioTrack);
            if (aDone != null)
            {
                aPath = audioTrack;
            }
            else
            {
                TryDeleteQuiet(audioTrack); TryDeleteQuiet(audioTrack + ".done");
                DownloadOptions audioOpt = Clone(o);
                audioOpt.AudioUrl = "";
                audioOpt.Url = o.AudioUrl;
                audioOpt.Mirrors.Clear();
                audioOpt.OutputPath = audioTrack;
                audioOpt.Dir = sidecarDir;
                audioOpt.Force = false;
                audioOpt.ResumeOutput = true;
                audioOpt.EnforceExistsConflict = false;
                var audio = await DownloadAsync(audioOpt, audioProgress, ct);
                if (!audio.Ok) return audio;
                aPath = audio.OutputPath;
                PairWriteDone(aPath + ".done", audio.Size, audio.Sha256);
            }

            string? ffmpeg = FindFfmpeg();
            string note = "";
            if (ffmpeg != null)
            {
                progress?.Report(new DownloadProgress { Done = 0, Total = 0, Fraction = 0.96, Note = "合并音视频", OutputPath = initialOutput });
                var run = await RunProcessAsync(ffmpeg, new[]
                {
                    "-y", "-hide_banner", "-loglevel", "error",
                    "-i", vPath, "-i", aPath,
                    "-c", "copy", "-movflags", "+faststart",
                    muxTmp
                }, ct);
                if (run.Ok && File.Exists(muxTmp) && new FileInfo(muxTmp).Length > 0)
                {
                    string sha = HashFile(muxTmp, ct);
                    File.Move(muxTmp, output, true);
                    long size = new FileInfo(output).Length;
                    completedOk = true;
                    progress?.Report(new DownloadProgress { Done = size, Total = size, Fraction = 1, OutputPath = output });
                    return new DownloadResult
                    {
                        Ok = true, ExitCode = 0, OutputPath = output, Size = size, Sha256 = sha,
                        Seconds = sw.Elapsed.TotalSeconds
                    };
                }
                note = "音视频合并失败（" + Shorten(run.Error, 160) + "）";
                TryDeleteQuiet(muxTmp);
            }
            else
            {
                note = "未找到 ffmpeg，音频未合并";
            }

            string realExt = PairRealVideoExt(o.Url);
            string stem = Path.GetFileNameWithoutExtension(output);
            string targetVideo = Path.Combine(Path.GetDirectoryName(output) ?? dir, stem + realExt);
            if (!string.Equals(Path.GetFullPath(targetVideo), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
            {
                int seq = 0;
                string baseStem = Path.GetFileNameWithoutExtension(targetVideo);
                string dirOf = Path.GetDirectoryName(targetVideo) ?? dir;
                while (File.Exists(targetVideo))
                {
                    seq++;
                    targetVideo = Path.Combine(dirOf, baseStem + " (" + seq.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")" + realExt);
                }
                output = targetVideo;
            }

            File.Move(vPath, output, true);
            long size2 = new FileInfo(output).Length;
            string sha2 = vSha.Length > 0 ? vSha : HashFile(output, ct);
            string audioKeep = Path.Combine(Path.GetDirectoryName(output) ?? dir,
                Path.GetFileNameWithoutExtension(output) + ".audio.m4s");
            try
            {
                if (File.Exists(audioKeep)) File.Delete(audioKeep);
                File.Move(aPath, audioKeep, true);
                note += "；音频已单独保存为 " + Path.GetFileName(audioKeep) + "，视频已按原始格式保存为 " + Path.GetFileName(output);
            }
            catch (Exception ex)
            {
                note += "；音频单独保存失败：" + ex.Message;
            }

            completedOk = true;
            progress?.Report(new DownloadProgress { Done = size2, Total = size2, Fraction = 1, OutputPath = output });
            return new DownloadResult
            {
                Ok = true, ExitCode = 0, OutputPath = output, Size = size2, Sha256 = sha2,
                Seconds = sw.Elapsed.TotalSeconds, Note = note
            };
        }
        finally
        {
            TryDeleteQuiet(muxTmp);
            if (completedOk)
            {
                try { if (Directory.Exists(sidecarDir)) Directory.Delete(sidecarDir, true); } catch { }
            }
            ReleaseOutput(initialOutput);
            if (!string.Equals(output, initialOutput, StringComparison.OrdinalIgnoreCase)) ReleaseOutput(output);
        }
    }

    private static DownloadOptions Clone(DownloadOptions o) => new()
    {
        Url = o.Url,
        OutputPath = o.OutputPath,
        Dir = o.Dir,
        Threads = o.Threads,
        ChunkKiB = o.ChunkKiB,
        Retries = o.Retries,
        LimitBytesPerSec = o.LimitBytesPerSec,
        Proxy = o.Proxy,
        Force = o.Force,
        Headers = new List<string>(o.Headers),
        Cookie = o.Cookie,
        Referer = o.Referer,
        AuthUser = o.AuthUser,
        AuthPass = o.AuthPass,
        Mirrors = new List<string>(o.Mirrors),
        AudioUrl = "",
        AutoFinalizeMedia = false,
        ThreadsMin = o.ThreadsMin,
        ThreadsMax = o.ThreadsMax,
        ResumeOutput = o.ResumeOutput,
        EnforceExistsConflict = o.EnforceExistsConflict,
        Http2PoolSize = o.Http2PoolSize,
        Http2StreamWindowKiB = o.Http2StreamWindowKiB,
        UserAgent = o.UserAgent
    };

    private static string ReservePairOutput(DownloadOptions o, string dir)
    {
        string path;
        if (!string.IsNullOrWhiteSpace(o.OutputPath))
        {
            path = Path.IsPathRooted(o.OutputPath)
                ? o.OutputPath
                : Path.Combine(dir, Path.GetFileName(o.OutputPath));
        }
        else
        {
            string name = CleanFileName(Fmt.GuessName(o.Url));
            if (name.Length == 0) name = "video";
            string stem = Path.GetFileNameWithoutExtension(name);
            if (stem.Length == 0) stem = "video";
            path = Path.Combine(dir, stem + ".mp4");
        }

        string parent = Path.GetDirectoryName(path) ?? dir;
        if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
        string fileStem = CleanFileName(Path.GetFileNameWithoutExtension(path));
        if (fileStem.Length == 0) fileStem = "video";

        return ReserveOutput(Path.Combine(parent, fileStem + ".mp4"), o, ".lensing-pair");
    }

    private static string Shorten(string text, int max)
    {
        text = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        if (text.Length <= max) return text;
        return text.Substring(0, max) + "…";
    }

    internal static string? FindFfmpeg()
    {
        if (string.Equals(Environment.GetEnvironmentVariable("LENSING_NO_FFMPEG"), "1", StringComparison.Ordinal))
            return null;
        string? envFfmpeg = Environment.GetEnvironmentVariable("LENSING_FFMPEG");
        if (!string.IsNullOrWhiteSpace(envFfmpeg))
        {
            string candidate = envFfmpeg.Trim().Trim('"');
            if (File.Exists(candidate)) return candidate;
        }
        string? pathVar = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathVar))
        {
            foreach (var raw in pathVar.Split(';'))
            {
                string dir = raw.Trim().Trim('"');
                if (dir.Length == 0) continue;
                try
                {
                    string candidate = Path.Combine(dir, "ffmpeg.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
        }
        string[] candidates =
        {
            Path.Combine(CoreEnv.AppDir, "ffmpeg.exe"),
            @"C:\ffmpeg\bin\ffmpeg.exe",
            @"D:\Tools\ffmpeg\bin\ffmpeg.exe",
            @"D:\Programs\ffmpeg\bin\ffmpeg.exe"
        };
        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static async Task<(bool Ok, string Error)> RunProcessAsync(string exe,
        IEnumerable<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = psi };
        process.Start();
        var errTask = process.StandardError.ReadToEndAsync();
        var outTask = process.StandardOutput.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); } catch { }
            throw;
        }
        string err = await errTask;
        _ = await outTask;
        return (process.ExitCode == 0, err);
    }
}
