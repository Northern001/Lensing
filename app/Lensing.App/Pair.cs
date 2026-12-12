using System.Diagnostics;
using System.IO;

namespace Lensing.App;

public sealed partial class DownloadEngine
{
    private static readonly object PairLock = new();
    private static readonly HashSet<string> PairReserved = new(StringComparer.OrdinalIgnoreCase);

    private sealed class DelegateProgress : IProgress<DownloadProgress>
    {
        private readonly Action<DownloadProgress> _sink;
        public DelegateProgress(Action<DownloadProgress> sink) => _sink = sink;
        public void Report(DownloadProgress value) => _sink(value);
    }

    private async Task<DownloadResult> DownloadPairAsync(DownloadOptions o, string dir,
        IProgress<DownloadProgress>? progress, CancellationToken ct, Stopwatch sw)
    {
        string output = ReservePairOutput(o, dir);
        string tempRoot = Path.Combine(Path.GetDirectoryName(output) ?? dir,
            ".lensing-pair-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        string videoTmp = Path.Combine(tempRoot, "video.m4s");
        string audioTmp = Path.Combine(tempRoot, "audio.m4s");
        string muxTmp = output + ".muxing.mp4";

        try
        {
            double vDone = 0, vTotal = 0, aDone = 0, aTotal = 0;
            var report = new DelegateProgress(p =>
            {
                long done = (long)vDone + (long)aDone;
                long total = vTotal > 0 && aTotal > 0 ? (long)vTotal + (long)aTotal : 0;
                progress?.Report(new DownloadProgress
                {
                    Done = done, Total = total, Speed = p.Speed, Eta = p.Eta,
                    Note = p.Total == 0 ? "准备中" : ""
                });
            });
            var videoProgress = new DelegateProgress(p =>
            {
                vDone = p.Done; vTotal = p.Total;
                progress?.Report(new DownloadProgress
                {
                    Done = (long)vDone, Total = 0, Speed = p.Speed, Eta = TimeSpan.Zero,
                    Fraction = p.Total > 0 ? 0.5 * p.Done / p.Total : null,
                    Note = "视频轨"
                });
            });
            var audioProgress = new DelegateProgress(p =>
            {
                aDone = p.Done; aTotal = p.Total;
                progress?.Report(new DownloadProgress
                {
                    Done = (long)aDone, Total = 0, Speed = p.Speed, Eta = TimeSpan.Zero,
                    Fraction = p.Total > 0 ? 0.5 + 0.45 * p.Done / p.Total : null,
                    Note = "音频轨"
                });
            });

            DownloadOptions videoOpt = Clone(o);
            videoOpt.AudioUrl = "";
            videoOpt.OutputPath = videoTmp;
            videoOpt.Force = true;
            videoOpt.Dir = tempRoot;
            var video = await DownloadAsync(videoOpt, videoProgress, ct);
            if (!video.Ok) return video;

            DownloadOptions audioOpt = Clone(o);
            audioOpt.AudioUrl = "";
            audioOpt.Url = o.AudioUrl;
            audioOpt.OutputPath = audioTmp;
            audioOpt.Force = true;
            audioOpt.Dir = tempRoot;
            var audio = await DownloadAsync(audioOpt, audioProgress, ct);
            if (!audio.Ok) return audio;

            string? ffmpeg = FindFfmpeg();
            string note = "";
            if (ffmpeg != null)
            {
                progress?.Report(new DownloadProgress { Done = 0, Total = 0, Fraction = 0.96, Note = "合并音视频" });
                var run = await RunProcessAsync(ffmpeg, new[]
                {
                    "-y", "-hide_banner", "-loglevel", "error",
                    "-i", video.OutputPath,
                    "-i", audio.OutputPath,
                    "-c", "copy", "-movflags", "+faststart",
                    muxTmp
                }, ct);
                if (run.Ok && File.Exists(muxTmp) && new FileInfo(muxTmp).Length > 0)
                {
                    string sha = HashFile(muxTmp, ct);
                    File.Move(muxTmp, output, true);
                    long size = new FileInfo(output).Length;
                    progress?.Report(new DownloadProgress { Done = size, Total = size });
                    return new DownloadResult
                    {
                        Ok = true, ExitCode = 0, OutputPath = output, Size = size, Sha256 = sha,
                        Seconds = sw.Elapsed.TotalSeconds
                    };
                }
                note = "音视频合并失败（" + Shorten(run.Error, 160) + "）";
                try { File.Delete(muxTmp); } catch { }
            }
            else
            {
                note = "未找到 ffmpeg，音频未合并";
            }

            // Keep the video track and leave the audio beside it.
            string sha2 = HashFile(video.OutputPath, ct);
            File.Move(video.OutputPath, output, true);
            long size2 = new FileInfo(output).Length;
            string audioKeep = Path.Combine(Path.GetDirectoryName(output) ?? dir,
                Path.GetFileNameWithoutExtension(output) + ".audio.m4s");
            try
            {
                if (File.Exists(audioKeep)) File.Delete(audioKeep);
                File.Move(audio.OutputPath, audioKeep);
                note += "；音频已单独保存为 " + Path.GetFileName(audioKeep);
            }
            catch
            {
                // audio-only loss is not fatal
            }

            return new DownloadResult
            {
                Ok = true, ExitCode = 0, OutputPath = output, Size = size2, Sha256 = sha2,
                Seconds = sw.Elapsed.TotalSeconds, Note = note
            };
        }
        catch (OperationCanceledException)
        {
            try { File.Delete(muxTmp); } catch { }
            throw;
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch { }
            lock (PairLock) PairReserved.Remove(output);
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
        Mirrors = new List<string>(o.Mirrors),
        AudioUrl = "",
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

        lock (PairLock)
        {
            for (int i = 0; i < 1000; i++)
            {
                string candidate = Path.Combine(parent, fileStem + (i == 0 ? "" : " (" + i + ")") + ".mp4");
                bool exists = File.Exists(candidate) || File.Exists(candidate + ".lensing") ||
                              File.Exists(candidate + ".lensing-hls");
                if (o.Force && i == 0 && PairReserved.Add(candidate))
                    return candidate;
                if (!exists && !PairReserved.Contains(candidate) && PairReserved.Add(candidate))
                    return candidate;
            }
            string fallback = Path.Combine(parent, fileStem + "_" + Environment.ProcessId + ".mp4");
            PairReserved.Add(fallback);
            return fallback;
        }
    }

    private static string Shorten(string text, int max)
    {
        text = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        if (text.Length <= max) return text;
        return text.Substring(0, max) + "…";
    }

    private static string? FindFfmpeg()
    {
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
            Path.Combine(App.AppDir, "ffmpeg.exe"),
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
