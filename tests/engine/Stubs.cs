// 引擎与 API 源码依赖的桌面端类型的最小替身；只保留编译所需的成员。
namespace Lensing.App;

public class Settings
{
    public string Dir = "", Proxy = "";
    public int Threads = 4;
    public Dictionary<string, string> NetdiskCookies = new();
    internal static readonly object SaveLock = new();

    public static string DefaultDownloadDir() => Path.GetTempPath();
    public void SetNetdiskCookie(string service, string value) => NetdiskCookies[service] = value;
    public void Save() { }
}

public static class CoreEnv
{
    public static string Version => "0.0.0";
    public static string AppDir => AppContext.BaseDirectory;
    public static Settings Config { get; } = new();
    public static void Log(string message) { }
    public static void Log(string message, string category, string level = "info") { }
}

public static class AppLog
{
    public static void Info(string cat, string msg) { }
    public static void Warn(string cat, string msg, Exception? ex = null) { }
    public static void Error(string cat, string msg, Exception? ex = null) { }
    public static void Write(string level, string cat, string msg, Exception? ex = null) { }
}

public static class Fmt
{
    public static string Bytes(double bytes)
    {
        if (bytes < 1024) return string.Format("{0:0} B", bytes);
        double kb = bytes / 1024.0;
        if (kb < 1024) return string.Format("{0:0.0} KB", kb);
        double mb = kb / 1024.0;
        if (mb < 1024) return string.Format("{0:0.00} MB", mb);
        return string.Format("{0:0.00} GB", mb / 1024.0);
    }
    public static string GuessName(string url)
    {
        var u = new Uri(url);
        string name = Path.GetFileName(u.AbsolutePath);
        return name.Length == 0 ? u.Host : name;
    }
}

public enum TaskState { Queued, Running, Paused, Done, Error, Cancelled }

public class TaskItem
{
    public int Id;
    public string Url = "", Name = "", OutputPath = "", Sha256 = "", Message = "";
    public double Done, Total, Speed, Seconds;
    public TimeSpan Eta;
    public TaskState State;
}

public class TaskRequest
{
    public string Url = "", Dir = "", Name = "", Referer = "", Cookie = "", UserAgent = "", AudioUrl = "";
    public string ResolveUrl = "", ResolveCookie = "", Password = "";
    public int Threads, ChunkKiB;
    public bool Force, IsApi, ViaExtractor, Start, ExplicitName;
    public DateTime? StartAt;
    public double RepeatMinutes;
    public List<string> Headers = new(), Mirrors = new(), Posts = new();
}

public class DownloadManager
{
    private readonly List<TaskItem> _tasks = new();
    public List<TaskItem> Snapshot() => _tasks.ToList();
    public TaskItem Add(TaskRequest r)
    {
        var task = new TaskItem { Id = _tasks.Count + 1, Url = r.Url };
        _tasks.Add(task);
        return task;
    }
    public void Cancel(TaskItem task) { }
    public void Pause(TaskItem task) { }
    public void Resume(TaskItem task) { }
}

public class ResolvedFile
{
    public string Url = "", FileName = "", Referer = "", Cookie = "", UserAgent = "", AudioUrl = "";
    public string Pending = "", Cleanup = "";
    public long Size;
}

public class ResolveResult
{
    public bool Handled;
    public string Error = "", Note = "";
    public List<ResolvedFile> Files = new();
}

public static class Resolver
{
    public static string Command() => "";
    public static Task<ResolveResult> RunAsync(string url, string cookie, string password,
        string command, CancellationToken ct, bool useProxy = false) => Task.FromResult(new ResolveResult());
}

public static class Extractor
{
    public static string Command() => "";
    public static bool IsAvailable => false;
    public static Task<ResolveResult> RunAsync(string url, string cookie, string password,
        CancellationToken ct, bool useProxy = true) => Task.FromResult(new ResolveResult());
}

public sealed record PanService(string Key);

public static class PanServices
{
    public static readonly PanService[] All = { new("baidu") };
    public static PanService? Of(string url) => null;
    public static string SanitizeCookie(string value) => (value ?? "").Replace("\r", "").Replace("\n", "").Trim();
}

public static class NetdiskAccountsWindow
{
    public static string SanitizeCookie(string value) => value;
}
