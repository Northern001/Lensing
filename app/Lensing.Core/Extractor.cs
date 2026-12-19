using System.IO;

namespace Lensing.App;

/// <summary>
/// Generic external extractor (protocol v1, same FILE lines as the resolver).
/// A wrapper such as extractors/ytdlp.py turns yt-dlp into this protocol so
/// sites with signed or separated streams (YouTube, X, ...) can feed the
/// normal download engine, including the audio-pair merge.
/// </summary>
public static class Extractor
{
    public static string DefaultCommand()
    {
        string dir = CoreEnv.AppDir;
        string exe = Path.Combine(dir, "extractors", "extract.exe");
        if (File.Exists(exe)) return Resolver.Quote(exe);
        string py = Path.Combine(dir, "extractors", "ytdlp.py");
        if (!File.Exists(py)) py = Path.Combine(dir, "extractors", "extract.py");
        if (!File.Exists(py)) return "";
        if (Resolver.OnPath("py.exe")) return "py -3 " + Resolver.Quote(py);
        if (Resolver.OnPath("python.exe")) return "python " + Resolver.Quote(py);
        return "";
    }

    public static string Command()
    {
        string configured = (CoreEnv.Config.Extractor ?? "").Trim();
        return configured.Length > 0 ? configured : DefaultCommand();
    }

    /// <summary>是否有可用的外部提取器：自定义命令、内置 yt-dlp 运行器或 Python 包装器。</summary>
    public static bool IsAvailable => Command().Length > 0 || YtDlp.ResolveTool() != null;

    /// <summary>运行外部提取器：自定义命令 → 原生 yt-dlp（不依赖 Python）→ 自带的 ytdlp.py 包装器。</summary>
    public static async Task<ResolveResult> RunAsync(string url, string cookie, string password,
        CancellationToken ct, bool useProxy)
    {
        string configured = (CoreEnv.Config.Extractor ?? "").Trim();
        if (configured.Length > 0)
            return await Resolver.RunAsync(url, cookie, password, configured, ct, useProxy);
        if (YtDlp.ResolveTool() != null)
            return await YtDlp.ExtractAsync(url, cookie, "Lensing/" + CoreEnv.Version,
                useProxy ? (CoreEnv.Config.Proxy ?? "").Trim() : "", ct);
        string fallback = DefaultCommand();
        if (fallback.Length > 0)
            return await Resolver.RunAsync(url, cookie, password, fallback, ct, useProxy);
        return new ResolveResult
        {
            Error = "未找到 yt-dlp：在 设置 → 连接 点「安装 yt-dlp」，或运行 py -m pip install -U yt-dlp"
        };
    }
}
