// 引擎、DownloadManager 与 API 源码依赖的桌面端类型的最小替身；只保留编译所需的成员。
namespace Lensing.App;

public class Settings
{
    public string Dir = "", Proxy = "", CategoryRules = "";
    public int Threads = 4, MaxConcurrent = 1;
    public long LimitKiB = 0;
    public bool AutoCategorize = false, AutoFinalizeMedia = false;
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
    public string Dir = "", Referer = "", Cookie = "", ResolveUrl = "", ResolveCookie = "";
    public string Password = "", Pending = "", Cleanup = "", UserAgent = "", AudioUrl = "";
    public string ExpectedSha256 = "";
    public double Done, Total, Speed, Seconds, Fraction, RepeatMinutes;
    public TimeSpan Eta;
    public TaskState State;
    public bool CancelRequested, PauseRequested, Force, IsApi, ViaExtractor, ExplicitName;
    public bool? FinalizeMedia;
    public int Threads, ChunkKiB;
    public DateTime? StartAt;
    public DateTime StartedAt;
    public List<string> Headers = new(), Mirrors = new(), Posts = new();
}

public static class TaskStore
{
    public static List<TaskItem> Load() => new();
    public static void Save(IEnumerable<TaskItem> tasks) { }
}

public static class Secret
{
    public static string CookieForHeader(string? value) => value ?? "";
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
    public List<ResolvedFile> Files { get; } = new();
}

public static class Resolver
{
    public static string CommandValue = "fake-resolver";
    public static Func<string, string, string, string, CancellationToken, bool, Task<ResolveResult>>? RunAsyncHook;
    public static Func<string, string, string, string, long, string, CancellationToken, Task<ResolveResult>>? RunDirectHook;
    public static Func<string, string, string, string, long, string, CancellationToken, Task<ResolveResult>>? CloudDirectHook;
    public static Func<string, string, string, Task<ResolveResult>>? CleanupHook;

    public static void ResetHooks()
    {
        CommandValue = "fake-resolver";
        RunAsyncHook = null;
        RunDirectHook = null;
        CloudDirectHook = null;
        CleanupHook = null;
    }

    public static string Command() => CommandValue;

    public static Task<ResolveResult> RunAsync(string url, string cookie, string password,
        string command, CancellationToken ct, bool useProxy = false) =>
        RunAsyncHook != null
            ? RunAsyncHook(url, cookie, password, command, ct, useProxy)
            : Task.FromResult(new ResolveResult { Error = "test stub: unexpected RunAsync" });

    public static Task<ResolveResult> RunDirectAsync(string command, string pending, string cleanup,
        string fileName, long size, string cookie, CancellationToken ct) =>
        RunDirectHook != null
            ? RunDirectHook(command, pending, cleanup, fileName, size, cookie, ct)
            : Task.FromResult(new ResolveResult { Error = "test stub: unexpected RunDirectAsync" });

    public static Task<ResolveResult> CloudDirectAsync(string command, string service, string id,
        string name, long size, string cookie, CancellationToken ct) =>
        CloudDirectHook != null
            ? CloudDirectHook(command, service, id, name, size, cookie, ct)
            : Task.FromResult(new ResolveResult { Error = "test stub: unexpected CloudDirectAsync" });

    public static Task<ResolveResult> RunCleanupAsync(string command, string cleanup, string cookie) =>
        CleanupHook != null
            ? CleanupHook(command, cleanup, cookie)
            : Task.FromResult(new ResolveResult { Handled = true });
}

public static class Extractor
{
    public static string Command() => "";
    public static bool IsAvailable => false;
    public static Task<ResolveResult> RunAsync(string url, string cookie, string password,
        CancellationToken ct, bool useProxy = true) => Task.FromResult(new ResolveResult());
}

public static class NetdiskAccountsWindow
{
    public static string SanitizeCookie(string value) => value;
}
