using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lensing.App;

/// <summary>
/// 结构化日志：同时写人类可读的 app.log 与 JSON Lines 的 Lensing.log.jsonl
/// （每行一条：ts / level / cat / msg / pid，异常另带 ex 堆栈）。文件超过 MaxBytes
/// 自动轮转保留一份 *.1。只在 GUI 启动或 CLI diag 时 Init 启用；未启用时写入为空操作，
/// 因此命令行下载不会在程序目录留下日志文件。
/// </summary>
public static class AppLog
{
    public const string TextName = "app.log";
    public const string JsonName = "Lensing.log.jsonl";

    public static bool Enabled { get; private set; }
    public static string Dir { get; private set; } = "";
    public static long MaxBytes { get; set; } = 1_000_000;

    private static readonly object Gate = new();
    private static readonly UTF8Encoding Utf8 = new(false);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static void Init(string dir)
    {
        try { Directory.CreateDirectory(dir); } catch { }
        Dir = dir;
        Enabled = true;
    }

    public static void Info(string cat, string msg) => Write("info", cat, msg, null);
    public static void Warn(string cat, string msg, Exception? ex = null) => Write("warn", cat, msg, ex);
    public static void Error(string cat, string msg, Exception? ex = null) => Write("error", cat, msg, ex);

    public static void Write(string level, string cat, string msg, Exception? ex = null)
    {
        if (!Enabled || Dir.Length == 0) return;
        lock (Gate)
        {
            try
            {
                var now = DateTimeOffset.Now;
                string head = now.ToString("yyyy-MM-dd HH:mm:ss") + " [" + level + "/" + cat + "] " + msg;
                if (ex != null) head += " :: " + ex.GetType().Name + ": " + ex.Message;
                RotateIfNeeded(Path.Combine(Dir, TextName));
                File.AppendAllText(Path.Combine(Dir, TextName), head + Environment.NewLine, Utf8);

                var entry = new LogEntry
                {
                    Ts = now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz"),
                    Level = level,
                    Cat = cat,
                    Msg = msg,
                    Pid = Environment.ProcessId
                };
                if (ex != null) entry.Ex = ex.ToString();
                RotateIfNeeded(Path.Combine(Dir, JsonName));
                File.AppendAllText(Path.Combine(Dir, JsonName), JsonSerializer.Serialize(entry, JsonOptions) + "\n", Utf8);
            }
            catch
            {
                // logging must never throw
            }
        }
    }

    private static void RotateIfNeeded(string path)
    {
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length >= MaxBytes)
                File.Move(path, path + ".1", true);
        }
        catch
        {
            // rotation is best-effort
        }
    }

    private sealed class LogEntry
    {
        [JsonPropertyName("ts")] public string Ts { get; set; } = "";
        [JsonPropertyName("level")] public string Level { get; set; } = "";
        [JsonPropertyName("cat")] public string Cat { get; set; } = "";
        [JsonPropertyName("msg")] public string Msg { get; set; } = "";
        [JsonPropertyName("pid")] public int Pid { get; set; }
        [JsonPropertyName("ex")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Ex { get; set; }
    }
}
