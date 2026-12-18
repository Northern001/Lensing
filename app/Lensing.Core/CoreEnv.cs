using System.IO;
using System.Reflection;

namespace Lensing.App;

/// <summary>
/// 核心层运行环境（桌面 GUI 与命令行 CLI 共用）：版本号、程序目录、当前配置、日志。
/// WPF 的 App 类把它的静态成员转发到这里；CLI 只依赖 CoreEnv。
/// </summary>
public static class CoreEnv
{
    public static string Version { get; } =
        (Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0)).ToString(3);
    public static string VersionLabel => "v" + Version;
    public static string AppDir => AppContext.BaseDirectory;

    /// <summary>当前配置（GUI 启动时从 Lensing.ini 载入；CLI 需要时自行赋值）。</summary>
    public static Settings Config { get; set; } = new();

    /// <summary>日志接收者（GUI 写 app.log）；为空则丢弃。</summary>
    public static Action<string>? LogSink { get; set; }

    public static void Log(string message)
    {
        try { LogSink?.Invoke(message); } catch { /* logging is best-effort */ }
    }
}
