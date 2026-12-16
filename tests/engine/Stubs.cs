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

public static class App
{
    public static string Version => "0.0.0";
    public static string AppDir => AppContext.BaseDirectory;
    public static Settings Config { get; } = new();
}

public static class Fmt
{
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
    public List<string> Headers = new(), Mirrors = new();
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
}

public sealed record PanService(string Key);

public static class PanServices
{
    public static readonly PanService[] All = { new("baidu") };
    public static PanService? Of(string url) => null;
}

public static class NetdiskAccountsWindow
{
    public static string SanitizeCookie(string value) => value;
}
