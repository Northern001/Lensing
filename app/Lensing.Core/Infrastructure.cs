using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Lensing.App;

public static class Secret
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("TurboGet.v1");

    public static bool IsProtected(string? value) =>
        !string.IsNullOrEmpty(value) && value.StartsWith("dpapi:", StringComparison.Ordinal);

    public static string Protect(string? value)
    {
        if (string.IsNullOrEmpty(value) || IsProtected(value)) return value ?? "";
        try
        {
            byte[] data = ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy,
                DataProtectionScope.CurrentUser);
            return "dpapi:" + Convert.ToBase64String(data);
        }
        catch
        {
            return value;
        }
    }

    /// <summary>网盘登录态可能是 JSON（如迅雷 {"cookie","authorization","refresh_token"}）：作为 HTTP Cookie 头发送前只取内层 cookie，绝不把整段凭据 JSON 当 Cookie 发出去。</summary>
    public static string CookieForHeader(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        string raw = value.Trim();
        if (raw.StartsWith("{", StringComparison.Ordinal))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(raw);
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object)
                    return doc.RootElement.TryGetProperty("cookie", out var c) &&
                           c.ValueKind == System.Text.Json.JsonValueKind.String
                        ? (c.GetString() ?? "").Trim()
                        : "";
            }
            catch
            {
                return "";
            }
        }
        return raw;
    }

    public static string Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (!IsProtected(value)) return value;
        try
        {
            byte[] data = Convert.FromBase64String(value.Substring(6));
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(data, Entropy,
                DataProtectionScope.CurrentUser));
        }
        catch
        {
            return "";
        }
    }
}

public static class Fmt
{
    public static string Bytes(double bytes)
    {
        if (bytes < 1024) return $"{bytes:0} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:0.0} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:0.00} MB";
        return $"{mb / 1024.0:0.00} GB";
    }

    public static string Speed(double bytesPerSec)
    {
        if (bytesPerSec <= 0.5) return "0 B/s";
        return Bytes(bytesPerSec) + "/s";
    }

    public static string Eta(TimeSpan t)
    {
        if (t <= TimeSpan.Zero || t.TotalDays > 99) return "--";
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}"
                                 : $"{t.Minutes:00}:{t.Seconds:00}";
    }

    public static string GuessName(string url)
    {
        try
        {
            var u = new Uri(url);
            string name = Uri.UnescapeDataString(Path.GetFileName(u.AbsolutePath));
            return string.IsNullOrWhiteSpace(name) ? u.Host : name;
        }
        catch
        {
            return url;
        }
    }
}

public class Settings
{
    public string Dir { get; set; } = DefaultDownloadDir();

    public static string DefaultDownloadDir()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
            if (key?.GetValue("{374DE290-123F-4565-9164-39C4925E467B}") is string raw &&
                raw.Length > 0)
            {
                string expanded = Environment.ExpandEnvironmentVariables(raw);
                if (Directory.Exists(expanded)) return expanded;
            }
        }
        catch
        {
            // fall back below
        }
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string downloads = Path.Combine(home, "Downloads");
        if (Directory.Exists(downloads)) return downloads;
        return home;
    }
    public int Threads { get; set; } = DownloadLimits.DefaultThreads;
    public int MaxConcurrent { get; set; } = 1;
    public bool ApiEnabled { get; set; } = true;
    public int Port { get; set; } = 8765;
    public string ApiToken { get; set; } = "";
    public string Proxy { get; set; } = "";
    public long LimitKiB { get; set; }
    public bool ClipboardWatch { get; set; }
    public bool CloseToTray { get; set; } = true;
    public bool NotifyDone { get; set; }
    public bool AutoStart { get; set; }
    public bool AutoCategorize { get; set; }
    public string CategoryRules { get; set; } = "";
    public bool AutoFinalizeMedia { get; set; }
    public string Post { get; set; } = "";
    public string OnComplete { get; set; } = "";
    public string Lang { get; set; } = "auto";
    public int UiScale { get; set; }
    public string Resolver { get; set; } = "";
    public string Extractor { get; set; } = "";
    public Dictionary<string, string> NetdiskCookies { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
    public double WinX { get; set; }
    public double WinY { get; set; }
    public double WinW { get; set; }
    public double WinH { get; set; }

    public static string IniPath => Path.Combine(CoreEnv.AppDir, "Lensing.ini");

    public Settings Clone()
    {
        var copy = (Settings)MemberwiseClone();
        copy.NetdiskCookies = new Dictionary<string, string>(NetdiskCookies,
            StringComparer.OrdinalIgnoreCase);
        return copy;
    }

    public static Settings Load()
    {
        try
        {
            StateDb.EnsureInitialized();
            var map = StateDb.LoadSettings();
            if (StateDb.GetMeta(StateDb.SettingsMigratedKey) == null)
            {
                // 1.6.0 首次启动：把旧的 Lensing.ini 一次性导入状态库；原文件保留为只读备份。
                var ini = ReadIniMap(IniPath);
                if (ini != null && ini.Count > 0)
                {
                    try
                    {
                        StateDb.SaveSettings(ini);
                        map = StateDb.LoadSettings();
                    }
                    catch (Exception ex)
                    {
                        CoreEnv.Log("settings import: " + ex.Message);
                    }
                }
                StateDb.SetMeta(StateDb.SettingsMigratedKey, ini != null ? "ini" : "none");
            }
            return FromMap(map);
        }
        catch (Exception ex)
        {
            // 状态库不可用（只读目录、文件损坏等）时退回旧的 ini，至少不让设置丢失。
            CoreEnv.Log("settings load: " + ex.Message);
            return FromMap(ReadIniMap(IniPath) ??
                           new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        }
    }

    private static Dictionary<string, string>? ReadIniMap(string path)
    {
        if (!File.Exists(path)) return null;
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in File.ReadAllLines(path, Encoding.UTF8))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#' || line[0] == '[') continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            map[line.Substring(0, eq).Trim()] = line.Substring(eq + 1);
        }
        return map;
    }

    private static Settings FromMap(Dictionary<string, string> map)
    {
        var s = new Settings();
        string Get(string k, string d) => map.TryGetValue(k, out var v) ? v : d;
        int GetInt(string k, int d) => int.TryParse(Get(k, ""), out var v) ? v : d;
        long GetLong(string k, long d) => long.TryParse(Get(k, ""), out var v) ? v : d;
        double GetDouble(string k, double d) =>
            double.TryParse(Get(k, ""), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : d;

        s.Dir = Get("dir", s.Dir);
        s.Threads = Math.Clamp(GetInt("threads", s.Threads), DownloadLimits.MinThreads, DownloadLimits.MaxThreads);
        s.MaxConcurrent = Math.Max(0, GetInt("maxConcurrent", s.MaxConcurrent));
        s.ApiEnabled = GetInt("apiEnabled", s.ApiEnabled ? 1 : 0) != 0;
        s.Port = Math.Clamp(GetInt("port", s.Port), 1, 65535);
        s.ApiToken = Secret.Unprotect(Get("apiToken", ""));
        s.Proxy = Secret.Unprotect(Get("proxy", ""));
        s.LimitKiB = Math.Max(0, GetLong("limit", 0));
        s.ClipboardWatch = GetInt("clipboardWatch", 0) != 0;
        s.CloseToTray = GetInt("closeToTray", 1) != 0;
        s.NotifyDone = GetInt("notifyDone", 0) != 0;
        s.AutoStart = GetInt("autoStart", 0) != 0;
        s.AutoCategorize = GetInt("autoCategorize", 0) != 0;
        s.CategoryRules = Get("categoryRules", "").Replace("\\n", "\n");
        s.AutoFinalizeMedia = GetInt("autoFinalizeMedia", 0) != 0;
        s.Post = Get("post", "");
        s.OnComplete = Get("onComplete", "");
        s.Lang = Get("lang", "auto");
        s.UiScale = GetInt("uiScale", 0);
        s.Resolver = Get("resolver", "");
        s.Extractor = Get("extractor", "");
        string cookieJson = Secret.Unprotect(Get("netdiskCookies", ""));
        if (cookieJson.Length > 0)
        {
            try
            {
                var cookieMap = JsonSerializer.Deserialize<Dictionary<string, string>>(cookieJson);
                if (cookieMap != null)
                {
                    s.NetdiskCookies = new Dictionary<string, string>(cookieMap,
                        StringComparer.OrdinalIgnoreCase);
                }
            }
            catch
            {
                // a corrupt cookie blob just means no saved logins
            }
        }
        s.WinX = GetDouble("winX", 0);
        s.WinY = GetDouble("winY", 0);
        s.WinW = GetDouble("winW", 0);
        s.WinH = GetDouble("winH", 0);
        return s;
    }

    /// <summary>界面线程与 API/CLI 线程保存配置时共用的一把锁。</summary>
    public static readonly object SaveLock = new();

    /// <summary>整体换新字典：API 线程写入时，其它线程可能正在读或序列化旧字典。</summary>
    public void SetNetdiskCookie(string service, string value)
    {
        lock (SaveLock)
        {
            NetdiskCookies = new Dictionary<string, string>(NetdiskCookies,
                StringComparer.OrdinalIgnoreCase) { [service] = value };
        }
    }

    /// <summary>界面线程和 API 线程都会保存，串行化以免争用同一个临时文件。</summary>
    public void Save()
    {
        lock (SaveLock) SaveCore();
    }

    private void SaveCore()
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["dir"] = Dir,
            ["threads"] = Threads.ToString(),
            ["maxConcurrent"] = MaxConcurrent.ToString(),
            ["apiEnabled"] = ApiEnabled ? "1" : "0",
            ["port"] = Port.ToString(),
            ["apiToken"] = Secret.Protect(ApiToken),
            ["proxy"] = Proxy.Contains('@') ? Secret.Protect(Proxy) : Proxy,
            ["limit"] = LimitKiB.ToString(),
            ["clipboardWatch"] = ClipboardWatch ? "1" : "0",
            ["closeToTray"] = CloseToTray ? "1" : "0",
            ["notifyDone"] = NotifyDone ? "1" : "0",
            ["autoStart"] = AutoStart ? "1" : "0",
            ["autoCategorize"] = AutoCategorize ? "1" : "0",
            ["categoryRules"] = CategoryRules,
            ["autoFinalizeMedia"] = AutoFinalizeMedia ? "1" : "0",
            ["post"] = Post,
            ["onComplete"] = OnComplete,
            ["lang"] = Lang,
            ["uiScale"] = UiScale.ToString(),
            ["resolver"] = Resolver,
            ["extractor"] = Extractor,
            ["netdiskCookies"] = NetdiskCookies.Count > 0
                ? Secret.Protect(JsonSerializer.Serialize(NetdiskCookies)) : "",
            ["winX"] = WinX.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["winY"] = WinY.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["winW"] = WinW.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["winH"] = WinH.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };

        try
        {
            StateDb.EnsureInitialized();
            StateDb.SaveSettings(values);
        }
        catch (Exception ex)
        {
            // 状态库写入失败时退回旧的 ini（原子替换），设置仍然可用。
            CoreEnv.Log("settings save: " + ex.Message);
            WriteIni(values);
        }
    }

    /// <summary>兼容兜底：状态库不可写时按老格式原子写 Lensing.ini，未知 key 原样保留。</summary>
    private static string IniValue(string key, string value) =>
        key.Equals("categoryRules", StringComparison.OrdinalIgnoreCase)
            ? value.Replace("\r", "").Replace("\n", "\\n")
            : value;

    private static void WriteIni(Dictionary<string, string> values)
    {
        var lines = new List<string>();
        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string path = IniPath;
        if (File.Exists(path))
        {
            foreach (var raw in File.ReadAllLines(path, Encoding.UTF8))
            {
                string line = raw.Trim();
                int eq = line.IndexOf('=');
                if (line.Length == 0 || line[0] == '#' || line[0] == '[' || eq <= 0)
                {
                    lines.Add(raw);
                    continue;
                }
                string key = line.Substring(0, eq).Trim();
                if (values.TryGetValue(key, out var v))
                {
                    lines.Add(key + "=" + IniValue(key, v));
                    written.Add(key);
                }
                else
                {
                    lines.Add(raw);
                }
            }
        }
        foreach (var pair in values)
        {
            if (!written.Contains(pair.Key)) lines.Add(pair.Key + "=" + IniValue(pair.Key, pair.Value));
        }

        string tmp = path + ".tmp." + Environment.ProcessId;
        File.WriteAllText(tmp, string.Join(Environment.NewLine, lines) + Environment.NewLine,
            new UTF8Encoding(false));
        using (var fs = new FileStream(tmp, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            fs.Flush(true);
        }
        File.Move(tmp, path, true);
    }
}

public enum TaskState { Queued, Running, Paused, Done, Error, Cancelled }

public class TaskItem : INotifyPropertyChanged
{
    private TaskState _state;
    private double _done, _total, _speed, _fraction;
    private TimeSpan _eta;
    private string _message = "";
    private string _outputPath = "";
    private string _sha256 = "";
    private string _name = "";

    public int Id { get; set; }
    public string Url { get; set; } = "";
    public string Name
    {
        get => _name;
        set { _name = value; Raise(nameof(Name)); }
    }
    public string Dir { get; set; } = "";
    public string Referer { get; set; } = "";
    public string Cookie { get; set; } = "";
    public string AudioUrl { get; set; } = "";
    public string ResolveUrl { get; set; } = "";
    public string ResolveCookie { get; set; } = "";
    public string Password { get; set; } = "";
    public string Pending { get; set; } = "";
    public string Cleanup { get; set; } = "";
    public string UserAgent { get; set; } = "";
    public bool Force { get; set; }
    public int Threads { get; set; } = DownloadLimits.DefaultThreads;
    public int ChunkKiB { get; set; }
    public List<string> Mirrors { get; set; } = new();
    public List<string> Posts { get; set; } = new();
    public List<string> Headers { get; set; } = new();
    public bool IsApi { get; set; }
    public bool ViaExtractor { get; set; }
    public bool ExplicitName { get; set; }
    /// <summary>true/false = 逐任务选择；null = 跟随设置里的 AutoFinalizeMedia。</summary>
    public bool? FinalizeMedia { get; set; }
    /// <summary>期望的 SHA-256（模型仓库文件用；空 = 不校验）。</summary>
    public string ExpectedSha256 { get; set; } = "";
    /// <summary>计划开始时间（本地时间；null = 不定时）。</summary>
    public DateTime? StartAt { get; set; }
    /// <summary>完成后多少分钟再次自动开始（0 = 不重复）。</summary>
    public double RepeatMinutes { get; set; }
    public int ApiId { get; set; }
    public int Pid { get; set; }
    public bool PauseRequested { get; set; }
    public bool CancelRequested { get; set; }
    public double Seconds { get; set; }
    public DateTime StartedAt { get; set; }
    public double LastApiDone { get; set; }
    public DateTime LastApiAt { get; set; }

    public TaskState State
    {
        get => _state;
        set
        {
            _state = value;
            Raise(nameof(State));
            Raise(nameof(StatusText));
            Raise(nameof(Glyph));
            Raise(nameof(Percent));
            Raise(nameof(PercentText));
            Raise(nameof(SpeedText));
            Raise(nameof(EtaText));
            Raise(nameof(MetaText));
        }
    }

    public double Fraction
    {
        get => _fraction;
        set { _fraction = Math.Clamp(value, 0, 1); Raise(nameof(Fraction)); Raise(nameof(Percent)); Raise(nameof(PercentText)); }
    }

    public double Done
    {
        get => _done;
        set { _done = value; Raise(nameof(Done)); Raise(nameof(Percent)); Raise(nameof(PercentText)); Raise(nameof(SizeText)); Raise(nameof(MetaText)); }
    }

    public double Total
    {
        get => _total;
        set { _total = value; Raise(nameof(Total)); Raise(nameof(Percent)); Raise(nameof(PercentText)); Raise(nameof(SizeText)); Raise(nameof(MetaText)); }
    }

    public double Speed
    {
        get => _speed;
        set { _speed = value; Raise(nameof(Speed)); Raise(nameof(SpeedText)); Raise(nameof(MetaText)); }
    }

    public TimeSpan Eta
    {
        get => _eta;
        set { _eta = value; Raise(nameof(Eta)); Raise(nameof(EtaText)); Raise(nameof(MetaText)); }
    }

    public string Message
    {
        get => Loc.T(_message);
        set { _message = value; Raise(nameof(Message)); }
    }

    public string OutputPath
    {
        get => _outputPath;
        set { _outputPath = value; Raise(nameof(OutputPath)); }
    }

    public string Sha256
    {
        get => _sha256;
        set { _sha256 = value; Raise(nameof(Sha256)); }
    }

    public double Percent
    {
        get
        {
            if (Total > 0) return Math.Clamp(Done / Total * 100.0, 0, 100);
            if (State == TaskState.Done) return 100;
            if (Fraction > 0) return Math.Clamp(Fraction * 100.0, 0, 100);
            return 0;
        }
    }
    public string PercentText
    {
        get
        {
            double p = Percent;
            if (p <= 0) return "";
            // 向下取整：下载中 99.5% 不能四舍五入成 100%；只有真正完成（State=Done）才显示 100%。
            int shown = (int)Math.Floor(p);
            if (shown >= 100) shown = State == TaskState.Done ? 100 : 99;
            return shown + "%";
        }
    }
    public string SizeText => Total > 0 ? $"{Fmt.Bytes(Done)} / {Fmt.Bytes(Total)}" : Fmt.Bytes(Done);
    public string SpeedText => State == TaskState.Running ? Fmt.Speed(Speed) : "--";
    public string EtaText => State == TaskState.Running ? Fmt.Eta(Eta) : "--";
    public string MetaText
    {
        get
        {
            if (State == TaskState.Running)
                return SizeText + "  ·  " + SpeedText + "  ·  " + EtaText;
            if (State == TaskState.Done)
                return Fmt.Bytes(Total) + "  ·  " + Loc.T("已完成");
            if (State == TaskState.Queued) return Loc.T("等待开始");
            if (State == TaskState.Error) return SizeText + "  ·  " + Loc.T("失败");
            if (State == TaskState.Paused) return SizeText + "  ·  " + Loc.T("已暂停");
            return SizeText;
        }
    }
    public string SourceText => IsApi ? Loc.T("扩展") : Loc.T("本机");
    public string StatusText => State switch
    {
        TaskState.Queued => Loc.T("排队"),
        TaskState.Running => Loc.T("下载中"),
        TaskState.Paused => Loc.T("已暂停"),
        TaskState.Done => Loc.T("已完成"),
        TaskState.Error => Loc.T("失败"),
        TaskState.Cancelled => Loc.T("已取消"),
        _ => ""
    };
    public string Glyph => State switch
    {
        TaskState.Done => "\uE73E",
        TaskState.Error => "\uEA39",
        TaskState.Paused => "\uE769",
        _ => "\uE896"
    };

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class TaskStore
{
    public static string PathFile => Path.Combine(CoreEnv.AppDir, "Lensing.tasks.json");

    public static List<TaskItem> Load()
    {
        try
        {
            StateDb.EnsureInitialized();
            if (StateDb.GetMeta(StateDb.TasksMigratedKey) == null)
            {
                // 1.6.0 首次启动：把旧的 Lensing.tasks.json（或更早的 Lensing.tasks）一次性导入状态库，
                // 旧文件原样保留作备份；写入标记后即使以后清空任务也不会再次导入。
                // 旧文件损坏时也要落下标记（并备份 .bad），否则每次启动都会卡在迁移分支、读不到库里已有的新任务。
                var imported = new List<TaskItem>();
                string marker = "none";
                try
                {
                    imported = LoadFromDiskLegacy();
                    if (imported.Count > 0) marker = "imported";
                }
                catch (Exception ex)
                {
                    marker = "corrupt";
                    CoreEnv.Log("tasks migration: " + ex.Message);
                    AppLog.Warn("storage", "tasks migration failed: " + ex.Message, ex);
                    try
                    {
                        if (File.Exists(PathFile)) File.Copy(PathFile, PathFile + ".bad", true);
                    }
                    catch
                    {
                        // best-effort backup only
                    }
                }
                if (imported.Count > 0) Save(imported);
                StateDb.SetMeta(StateDb.TasksMigratedKey, marker);
                CoreEnv.Log("tasks imported: " + imported.Count + (marker == "corrupt" ? " (legacy file corrupt)" : ""));
            }
            return LoadFromDbRows();
        }
        catch (Exception ex)
        {
            CoreEnv.Log("tasks load: " + ex.Message);
            AppLog.Error("storage", "tasks load: " + ex.Message, ex);
            try
            {
                if (File.Exists(PathFile)) File.Copy(PathFile, PathFile + ".bad", true);
            }
            catch
            {
                // best-effort backup only
            }
            try
            {
                return LoadFromDiskLegacy();
            }
            catch
            {
                return new List<TaskItem>();
            }
        }
    }

    private static List<TaskItem> LoadFromDbRows()
    {
        var list = new List<TaskItem>();
        foreach (var row in StateDb.LoadTaskRows())
        {
            try
            {
                var d = JsonSerializer.Deserialize<TaskDto>(row.Data);
                if (d != null) list.Add(FromDto(d));
            }
            catch (Exception ex)
            {
                CoreEnv.Log("tasks row " + row.Id + ": " + ex.Message);
            }
        }
        return list;
    }

    private static TaskItem FromDto(TaskDto d) => new()
    {
        Id = d.Id, Url = d.Url, Name = d.Name, Dir = d.Dir, Referer = d.Referer,
        Cookie = Secret.CookieForHeader(Secret.Unprotect(d.CookieSecret)), AudioUrl = d.AudioUrl ?? "",
        ResolveUrl = d.ResolveUrl ?? "", ResolveCookie = Secret.Unprotect(d.ResolveCookieSecret),
        IsApi = d.IsApi,
        Password = Secret.Unprotect(d.PasswordSecret), UserAgent = d.UserAgent ?? "",
        Pending = d.Pending ?? "", Cleanup = d.Cleanup ?? "",
        Force = d.Force, Threads = d.Threads, ChunkKiB = d.ChunkKiB,
        Mirrors = d.Mirrors ?? new List<string>(), Posts = d.Posts ?? new List<string>(),
        ViaExtractor = d.ViaExtractor, ExplicitName = d.ExplicitName,
        FinalizeMedia = d.FinalizeMedia, ExpectedSha256 = d.ExpectedSha256 ?? "",
        StartAt = d.StartAt, RepeatMinutes = d.RepeatMinutes,
        State = d.State is TaskState.Running or TaskState.Queued ? TaskState.Paused : d.State,
        Done = d.Done, Total = d.Total, OutputPath = d.OutputPath,
        Message = d.Message, Sha256 = d.Sha256, Seconds = d.Seconds
    };

    /// <summary>旧格式读取（只用于首次迁移和状态库失败时的兜底）：Lensing.tasks.json → Lensing.tasks。</summary>
    private static List<TaskItem> LoadFromDiskLegacy()
    {
        if (!File.Exists(PathFile)) return LoadLegacy();
        var dtos = JsonSerializer.Deserialize<List<TaskDto>>(File.ReadAllText(PathFile, Encoding.UTF8));
        if (dtos == null) return new List<TaskItem>();
        var list = new List<TaskItem>();
        foreach (var d in dtos) list.Add(FromDto(d));
        return list;
    }

    private static bool LooksHttp(string url) =>
        url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static List<TaskItem> LoadLegacy()
    {
        var list = new List<TaskItem>();
        string[] candidates =
        {
            Path.Combine(CoreEnv.AppDir, "Lensing.tasks"),
            Path.Combine(CoreEnv.AppDir, "TurboGet.tasks")
        };
        string? file = candidates.FirstOrDefault(File.Exists);
        if (file == null) return list;

        var sections = new List<Dictionary<string, string>>();
        Dictionary<string, string>? current = null;
        try
        {
            foreach (var raw in File.ReadAllLines(file, Encoding.UTF8))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                if (line.Equals("[task]", StringComparison.OrdinalIgnoreCase))
                {
                    current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    sections.Add(current);
                    continue;
                }
                if (current == null) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                current[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
            }
        }
        catch
        {
            return list;
        }

        int id = 1;
        foreach (var section in sections)
        {
            section.TryGetValue("url", out var url);
            url ??= "";
            if (!LooksHttp(url) && section.TryGetValue("urlsecret", out var secret))
                url = Secret.Unprotect(secret);
            if (!LooksHttp(url)) continue;

            section.TryGetValue("output", out var output);
            output ??= "";
            string name = Path.GetFileName(output);
            if (name.Length == 0) name = Fmt.GuessName(url);

            section.TryGetValue("state", out var state);
            TaskState taskState = state?.ToLowerInvariant() switch
            {
                "done" => TaskState.Done,
                "error" => TaskState.Error,
                "cancelled" => TaskState.Cancelled,
                _ => TaskState.Paused
            };
            long.TryParse(section.GetValueOrDefault("done"), out long done);
            long.TryParse(section.GetValueOrDefault("total"), out long total);
            int.TryParse(section.GetValueOrDefault("threads"), out int threads);
            int.TryParse(section.GetValueOrDefault("chunk"), out int chunk);

            list.Add(new TaskItem
            {
                Id = id++,
                Url = url,
                Name = name,
                Dir = section.GetValueOrDefault("dir") ?? "",
                Referer = section.GetValueOrDefault("referer") ?? "",
                Threads = threads >= DownloadLimits.MinThreads && threads <= DownloadLimits.MaxThreads
                    ? threads : DownloadLimits.DefaultThreads,
                ChunkKiB = Math.Max(0, chunk),
                State = taskState,
                Done = done,
                Total = total,
                OutputPath = output,
                Message = section.GetValueOrDefault("message") ?? "",
                Sha256 = section.GetValueOrDefault("sha256") ?? ""
            });
        }
        return list;
    }

    public static void Save(IEnumerable<TaskItem> tasks)
    {
        var dtos = tasks.Select(t => new TaskDto
        {
            Id = t.Id, Url = t.Url, Name = t.Name, Dir = t.Dir, Referer = t.Referer,
            IsApi = t.IsApi, ViaExtractor = t.ViaExtractor, ExplicitName = t.ExplicitName,
            FinalizeMedia = t.FinalizeMedia, ExpectedSha256 = t.ExpectedSha256,
            StartAt = t.StartAt, RepeatMinutes = t.RepeatMinutes,
            CookieSecret = Secret.Protect(Secret.CookieForHeader(t.Cookie)), AudioUrl = t.AudioUrl, Force = t.Force,
            ResolveUrl = t.ResolveUrl, ResolveCookieSecret = Secret.Protect(t.ResolveCookie),
            PasswordSecret = Secret.Protect(t.Password), UserAgent = t.UserAgent,
            Pending = t.Pending, Cleanup = t.Cleanup,
            Threads = t.Threads, ChunkKiB = t.ChunkKiB,
            Mirrors = t.Mirrors, Posts = t.Posts, State = t.State, Done = t.Done, Total = t.Total,
            OutputPath = t.OutputPath, Message = t.Message, Sha256 = t.Sha256,
            Seconds = t.Seconds
        }).ToList();
        var rows = new List<TaskRow>();
        for (int i = 0; i < dtos.Count; i++)
        {
            var d = dtos[i];
            rows.Add(new TaskRow
            {
                Id = d.Id > 0 ? d.Id : i + 1,
                Pos = i,
                State = d.State.ToString(),
                Name = d.Name,
                Url = d.Url,
                OutputPath = d.OutputPath,
                Done = d.Done,
                Total = d.Total,
                Sha256 = d.Sha256,
                Seconds = d.Seconds,
                Message = d.Message,
                Data = JsonSerializer.Serialize(d)
            });
        }
        StateDb.SaveTaskRows(rows);
    }

    private class TaskDto
    {
        public int Id { get; set; }
        public string Url { get; set; } = "";
        public string Name { get; set; } = "";
        public string Dir { get; set; } = "";
        public string Referer { get; set; } = "";
        public string CookieSecret { get; set; } = "";
        public string? AudioUrl { get; set; }
        public string? ResolveUrl { get; set; }
        public string? ResolveCookieSecret { get; set; }
        public string? PasswordSecret { get; set; }
        public string? UserAgent { get; set; }
        public string? Pending { get; set; }
        public string? Cleanup { get; set; }
        public bool Force { get; set; }
        public bool IsApi { get; set; }
        public bool ViaExtractor { get; set; }
        public bool ExplicitName { get; set; }
        public bool? FinalizeMedia { get; set; }
        public string? ExpectedSha256 { get; set; }
        public DateTime? StartAt { get; set; }
        public double RepeatMinutes { get; set; }
        public int Threads { get; set; }
        public int ChunkKiB { get; set; }
        public List<string>? Mirrors { get; set; }
        public List<string>? Posts { get; set; }
        public TaskState State { get; set; }
        public double Done { get; set; }
        public double Total { get; set; }
        public string OutputPath { get; set; } = "";
        public string Message { get; set; } = "";
        public string Sha256 { get; set; } = "";
        public double Seconds { get; set; }
    }
}
