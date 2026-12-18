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

    /// <summary>程序目录（数据库、配置备份与日志都在这里）；测试可改为临时目录。</summary>
    public static string AppDir { get; set; } = AppContext.BaseDirectory;

    /// <summary>当前配置（GUI 启动时从状态库载入；CLI 需要时自行赋值）。</summary>
    public static Settings Config { get; set; } = new();

    /// <summary>普通日志（core 类别）；只有 GUI 启动或 CLI diag 初始化过 AppLog 后才会落盘。</summary>
    public static void Log(string message) => AppLog.Info("core", message);

    /// <summary>带类别/级别的结构化日志。</summary>
    public static void Log(string message, string category, string level = "info")
        => AppLog.Write(level, category, message);
}
