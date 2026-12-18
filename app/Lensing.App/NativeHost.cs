using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Lensing.App;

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
