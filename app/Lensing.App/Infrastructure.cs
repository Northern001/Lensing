using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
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
    public int Threads { get; set; } = 8;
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

    public static string IniPath => Path.Combine(App.AppDir, "Lensing.ini");

    public Settings Clone()
    {
        var copy = (Settings)MemberwiseClone();
        copy.NetdiskCookies = new Dictionary<string, string>(NetdiskCookies,
            StringComparer.OrdinalIgnoreCase);
        return copy;
    }

    public static Settings Load()
    {
        var s = new Settings();
        string path = IniPath;
        if (!File.Exists(path)) return s;
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in File.ReadAllLines(path, Encoding.UTF8))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#' || line[0] == '[') continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            map[line.Substring(0, eq).Trim()] = line.Substring(eq + 1);
        }
        string Get(string k, string d) => map.TryGetValue(k, out var v) ? v : d;
        int GetInt(string k, int d) => int.TryParse(Get(k, ""), out var v) ? v : d;
        long GetLong(string k, long d) => long.TryParse(Get(k, ""), out var v) ? v : d;
        double GetDouble(string k, double d) =>
            double.TryParse(Get(k, ""), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : d;

        s.Dir = Get("dir", s.Dir);
        s.Threads = Math.Clamp(GetInt("threads", s.Threads), 1, 32);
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

    internal static readonly object SaveLock = new();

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

        // Keep unknown keys (CLI-only options and future versions) intact.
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
                    lines.Add(key + "=" + v);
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
            if (!written.Contains(pair.Key)) lines.Add(pair.Key + "=" + pair.Value);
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
    public int Threads { get; set; } = 8;
    public int ChunkKiB { get; set; }
    public List<string> Mirrors { get; set; } = new();
    public List<string> Posts { get; set; } = new();
    public List<string> Headers { get; set; } = new();
    public bool IsApi { get; set; }
    public bool ViaExtractor { get; set; }
    public bool ExplicitName { get; set; }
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
            Raise(nameof(StatusBrush));
            Raise(nameof(ProgressBrush));
            Raise(nameof(Glyph));
            Raise(nameof(GlyphBrush));
            Raise(nameof(GlyphBackground));
            Raise(nameof(PauseVisibility));
            Raise(nameof(ResumeVisibility));
            Raise(nameof(OpenVisibility));
            Raise(nameof(ApiVisibility));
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
        set { _done = value; Raise(nameof(Done)); Raise(nameof(Percent)); Raise(nameof(SizeText)); Raise(nameof(MetaText)); }
    }

    public double Total
    {
        get => _total;
        set { _total = value; Raise(nameof(Total)); Raise(nameof(Percent)); Raise(nameof(SizeText)); Raise(nameof(MetaText)); }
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
    public string PercentText => Percent > 0 ? $"{Percent:0}%" : "";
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
    private static readonly Dictionary<string, Brush> BrushCache = new();

    public static Brush BrushOf(string hex)
    {
        lock (BrushCache)
        {
            if (BrushCache.TryGetValue(hex, out var cached)) return cached;
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            BrushCache[hex] = brush;
            return brush;
        }
    }

    public Brush StatusBrush => BrushOf(State switch
    {
        TaskState.Done => "#0F7B0F",
        TaskState.Running => "#0067C0",
        TaskState.Paused => "#C25010",
        TaskState.Error => "#C42B1C",
        _ => "#8A8A8A"
    });
    public Brush ProgressBrush => BrushOf(State switch
    {
        TaskState.Done => "#0F7B0F",
        TaskState.Paused => "#C25010",
        TaskState.Error => "#C42B1C",
        TaskState.Cancelled => "#9A9A9A",
        _ => "#0067C0"
    });
    public string Glyph => State switch
    {
        TaskState.Done => "\uE73E",
        TaskState.Error => "\uEA39",
        TaskState.Paused => "\uE769",
        _ => "\uE896"
    };
    public Brush GlyphBrush => BrushOf(State switch
    {
        TaskState.Done => "#0F7B0F",
        TaskState.Error => "#C42B1C",
        TaskState.Paused => "#C25010",
        _ => "#0067C0"
    });
    public Brush GlyphBackground => BrushOf(State switch
    {
        TaskState.Done => "#E6F4E6",
        TaskState.Error => "#FCE9E7",
        TaskState.Paused => "#FDF0E7",
        _ => "#E8F1FB"
    });
    public System.Windows.Visibility PauseVisibility =>
        State is TaskState.Running or TaskState.Queued ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public System.Windows.Visibility ResumeVisibility =>
        State is TaskState.Paused or TaskState.Error or TaskState.Cancelled ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public System.Windows.Visibility OpenVisibility =>
        State == TaskState.Done ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public System.Windows.Visibility ApiVisibility =>
        IsApi ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class TaskStore
{
    public static string PathFile => Path.Combine(App.AppDir, "Lensing.tasks.json");

    public static List<TaskItem> Load()
    {
        try
        {
            if (!File.Exists(PathFile))
            {
                var legacy = LoadLegacy();
                if (legacy.Count > 0)
                {
                    try { Save(legacy); } catch { }
                }
                return legacy;
            }
            var dtos = JsonSerializer.Deserialize<List<TaskDto>>(File.ReadAllText(PathFile, Encoding.UTF8));
            if (dtos == null) return new List<TaskItem>();
            var list = new List<TaskItem>();
            foreach (var d in dtos)
            {
                var t = new TaskItem
                {
                    Id = d.Id, Url = d.Url, Name = d.Name, Dir = d.Dir, Referer = d.Referer,
                    Cookie = Secret.Unprotect(d.CookieSecret), AudioUrl = d.AudioUrl ?? "",
                    ResolveUrl = d.ResolveUrl ?? "", ResolveCookie = Secret.Unprotect(d.ResolveCookieSecret),
                    Password = Secret.Unprotect(d.PasswordSecret), UserAgent = d.UserAgent ?? "",
                    Pending = d.Pending ?? "", Cleanup = d.Cleanup ?? "",
                    Force = d.Force, Threads = d.Threads, ChunkKiB = d.ChunkKiB,
                    Mirrors = d.Mirrors ?? new List<string>(), Posts = d.Posts ?? new List<string>(),
                    ViaExtractor = d.ViaExtractor, ExplicitName = d.ExplicitName,
                    State = d.State is TaskState.Running or TaskState.Queued ? TaskState.Paused : d.State,
                    Done = d.Done, Total = d.Total, OutputPath = d.OutputPath,
                    Message = d.Message, Sha256 = d.Sha256, Seconds = d.Seconds
                };
                list.Add(t);
            }
            return list;
        }
        catch (Exception ex)
        {
            // 下一次保存会覆盖原文件，先留一份备份，避免任务列表直接丢失。
            App.Log("tasks load: " + ex.Message);
            try { File.Copy(PathFile, PathFile + ".bad", true); } catch { }
            return new List<TaskItem>();
        }
    }

    private static List<TaskItem> LoadLegacy()
    {
        var list = new List<TaskItem>();
        string[] candidates =
        {
            Path.Combine(App.AppDir, "Lensing.tasks"),
            Path.Combine(App.AppDir, "TurboGet.tasks")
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
            if (!DownloadEngine.IsHttp(url) && section.TryGetValue("urlsecret", out var secret))
                url = Secret.Unprotect(secret);
            if (!DownloadEngine.IsHttp(url)) continue;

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
                Threads = threads >= 1 && threads <= 32 ? threads : 8,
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
        var dtos = tasks.Where(t => !t.IsApi).Select(t => new TaskDto
        {
            Id = t.Id, Url = t.Url, Name = t.Name, Dir = t.Dir, Referer = t.Referer,
            ViaExtractor = t.ViaExtractor, ExplicitName = t.ExplicitName,
            CookieSecret = Secret.Protect(t.Cookie), AudioUrl = t.AudioUrl, Force = t.Force,
            ResolveUrl = t.ResolveUrl, ResolveCookieSecret = Secret.Protect(t.ResolveCookie),
            PasswordSecret = Secret.Protect(t.Password), UserAgent = t.UserAgent,
            Pending = t.Pending, Cleanup = t.Cleanup,
            Threads = t.Threads, ChunkKiB = t.ChunkKiB,
            Mirrors = t.Mirrors, Posts = t.Posts, State = t.State, Done = t.Done, Total = t.Total,
            OutputPath = t.OutputPath, Message = t.Message, Sha256 = t.Sha256,
            Seconds = t.Seconds
        }).ToList();
        string tmp = PathFile + ".tmp." + Environment.ProcessId;
        File.WriteAllText(tmp, JsonSerializer.Serialize(dtos, new JsonSerializerOptions { WriteIndented = true }),
            new UTF8Encoding(false));
        using (var fs = new FileStream(tmp, FileMode.Open, FileAccess.ReadWrite, FileShare.Read)) fs.Flush(true);
        File.Move(tmp, PathFile, true);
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
        public bool ViaExtractor { get; set; }
        public bool ExplicitName { get; set; }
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

public static class NativeHost
{
    private const string DevId = "nccabneokjklhpbchcnmfofhhngipjhp";
    private const string OldDevId = "gjkcpjgebdbihimlaegegcbpekcihkic";
    private const string StoreId = "lagknohbkbcgegjngbnlaffckppciab";

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string? cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr h, StringBuilder buf, int n);
    [DllImport("user32.dll")]
    private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    private delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int L, T, R, B; }

    // Posted by a second instance to ask the running app to show/activate its
    // WPF window in-process. Calling Win32 ShowWindow from another process can
    // reveal the HWND without WPF knowing, leaving a blank white surface.
    public static readonly uint ShowWindowMessage = RegisterWindowMessageW("Lensing.ShowWindow");

    public static void Register()
    {
        try
        {
            // Prefer the per-user installation when it exists: a portable or
            // development copy must not steal the browser's native host
            // registration from the installed app.
            string self = Path.Combine(App.AppDir, "lensing-gui.exe");
            string installedDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "Lensing");
            string installed = Path.Combine(installedDir, "lensing-gui.exe");
            string exe = File.Exists(installed) ? installed : self;
            string hostDir = Path.GetDirectoryName(exe) ?? App.AppDir;

            string escaped = exe.Replace("\\", "\\\\").Replace("\"", "\\\"");
            string json = "{\n" +
                          "  \"name\": \"com.lensing.host\",\n" +
                          "  \"description\": \"Lensing launcher\",\n" +
                          "  \"path\": \"" + escaped + "\",\n" +
                          "  \"type\": \"stdio\",\n" +
                          "  \"allowed_origins\": [\n" +
                          "    \"chrome-extension://" + DevId + "/\",\n" +
                          "    \"chrome-extension://" + OldDevId + "/\",\n" +
                          "    \"chrome-extension://" + StoreId + "/\"\n" +
                          "  ]\n" +
                          "}\n";
            string manifest = Path.Combine(hostDir, "com.lensing.host.json");
            File.WriteAllText(manifest, json, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(hostDir, "com.turboget.host.json"),
                json.Replace("com.lensing.host", "com.turboget.host"), new UTF8Encoding(false));

            foreach (var root in new[] { "Software\\Microsoft\\Edge\\NativeMessagingHosts\\",
                                          "Software\\Google\\Chrome\\NativeMessagingHosts\\" })
            {
                using var k1 = Registry.CurrentUser.CreateSubKey(root + "com.lensing.host");
                k1?.SetValue(null, manifest);
                using var k2 = Registry.CurrentUser.CreateSubKey(root + "com.turboget.host");
                k2?.SetValue(null, manifest);
            }
        }
        catch
        {
            // Host registration is best-effort; the HTTP API still works.
        }
    }

    public static void Run()
    {
        using var stdin = Console.OpenStandardInput();
        using var stdout = Console.OpenStandardOutput();
        var settings = Settings.Load();
        int port = settings.Port;
        while (true)
        {
            var lenBuf = new byte[4];
            if (!ReadExact(stdin, lenBuf, 4)) break;
            int len = BitConverter.ToInt32(lenBuf, 0);
            if (len <= 0 || len > 1024 * 1024) break;
            var payload = new byte[len];
            if (!ReadExact(stdin, payload, len)) break;
            string frame = Encoding.UTF8.GetString(payload);
            string reply;
            if (!frame.Contains("ensure", StringComparison.OrdinalIgnoreCase))
            {
                reply = "{\"ok\":false,\"error\":\"unknown command\"}";
            }
            else if (PortOpen(port))
            {
                reply = "{\"ok\":true,\"port\":" + port + "}";
            }
            else
            {
                try { Process.Start(new ProcessStartInfo(Path.Combine(App.AppDir, "lensing-gui.exe")) { UseShellExecute = true }); }
                catch { }
                bool up = false;
                for (int i = 0; i < 50; i++)
                {
                    if (PortOpen(port)) { up = true; break; }
                    Thread.Sleep(200);
                }
                reply = up
                    ? "{\"ok\":true,\"port\":" + port + "}"
                    : "{\"ok\":false,\"error\":\"应用已启动，但本地 API 没有就绪（检查设置里的开关与端口）\",\"port\":" + port + "}";
            }
            var bytes = Encoding.UTF8.GetBytes(reply);
            stdout.Write(BitConverter.GetBytes(bytes.Length), 0, 4);
            stdout.Write(bytes, 0, bytes.Length);
            stdout.Flush();
        }
    }

    private static bool ReadExact(Stream s, byte[] buf, int n)
    {
        int off = 0;
        while (off < n)
        {
            int got = s.Read(buf, off, n - off);
            if (got <= 0) return false;
            off += got;
        }
        return true;
    }

    private static bool PortOpen(int port)
    {
        try
        {
            using var c = new TcpClient();
            var task = c.ConnectAsync("127.0.0.1", port);
            return task.Wait(250) && c.Connected;
        }
        catch { return false; }
    }

    public static void ActivateExisting()
    {
        var h = FindWindowW(null, "Lensing 下载管理器");
        if (h == IntPtr.Zero) h = FindWindowW(null, "Lensing");
        if (h != IntPtr.Zero)
        {
            PostMessageW(h, ShowWindowMessage, IntPtr.Zero, IntPtr.Zero);
            return;
        }
        // 主窗口标题会随界面语言翻译（如 "Lensing Download Manager"），按固定标题找不到时，
        // 改为给同名的另一个实例的所有顶层窗口发「显示」消息，由主窗口自己响应。
        try
        {
            string name = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "");
            if (name.Length == 0 || string.Equals(name, "dotnet", StringComparison.OrdinalIgnoreCase)) return;
            int self = Environment.ProcessId;
            foreach (var p in Process.GetProcessesByName(name))
            {
                if (p.Id == self) continue;
                uint target = (uint)p.Id;
                EnumWindows((hwnd, _) =>
                {
                    GetWindowThreadProcessId(hwnd, out uint pid);
                    if (pid == target) PostMessageW(hwnd, ShowWindowMessage, IntPtr.Zero, IntPtr.Zero);
                    return true;
                }, IntPtr.Zero);
                break;
            }
        }
        catch
        {
            // best-effort activation
        }
    }

    // 托盘弹层菜单沿用经典做法（KB Q135788）：弹出前让本进程窗口取得前台，
    // 关闭后再发一条 WM_NULL，下一次点别处才会正常激活。
    public static void ClaimForeground(IntPtr h) => SetForegroundWindow(h);
    public static void EndMenuForeground(IntPtr h) => PostMessageW(h, 0, IntPtr.Zero, IntPtr.Zero);

    // 托盘图标的悬停提示是资源管理器的 XAML 弹出窗（Xaml_WindowedPopupClass /
    // “主机弹出窗口”）。右键菜单弹出后它可能才冒出来并压在菜单上，这里只隐藏
    // 光标附近那一个，不碰任务栏/开始菜单其它弹出层。用隐藏而不是 WM_CLOSE：
    // 让资源管理器销毁这个窗会扰动前台，导致菜单弹层的鼠标输入被吞掉。
    public static void CloseTrayTooltip()
    {
        try
        {
            IntPtr tray = FindWindowW("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero) return;
            GetWindowThreadProcessId(tray, out uint shellPid);
            if (!GetCursorPos(out POINT pt)) return;
            EnumWindows((h, _) =>
            {
                if (!IsWindowVisible(h)) return true;
                GetWindowThreadProcessId(h, out uint pid);
                if (pid != shellPid) return true;
                var cls = new StringBuilder(64);
                GetClassNameW(h, cls, cls.Capacity);
                if (!string.Equals(cls.ToString(), "Xaml_WindowedPopupClass", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (!GetWindowRect(h, out RECT r)) return true;
                if (r.R < pt.X - 420 || r.L > pt.X + 420 || r.B < pt.Y - 420 || r.T > pt.Y + 420)
                    return true;
                ShowWindow(h, 0); // SW_HIDE
                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            // the tooltip is cosmetic; failing to hide it is harmless
        }
    }

    // Windows 11 的托盘溢出面板（XAML 岛窗口）右键托盘图标后不会自己收起，
    // 会和我们的弹出菜单叠在一起、还会冒出图标提示；它在前台时先发一个 Esc 让它关闭。
    // 只在确认前台是溢出面板时才发，不会碰到用户正在用的别的窗口。
    public static void DismissTrayFlyout()
    {
        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return;
            var cls = new StringBuilder(64);
            GetClassNameW(fg, cls, cls.Capacity);
            if (!cls.ToString().Contains("Overflow", StringComparison.OrdinalIgnoreCase)) return;
            keybd_event(0x1B, 0, 0, UIntPtr.Zero);
            keybd_event(0x1B, 0, 2, UIntPtr.Zero);
        }
        catch
        {
            // dismissing the flyout is cosmetic; the menu still works without it
        }
    }
}
