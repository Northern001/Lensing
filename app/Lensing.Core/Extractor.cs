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
}
