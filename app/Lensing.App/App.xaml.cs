using System.IO;
using System.Threading;
using System.Windows;
using Wpf.Ui.Appearance;

namespace Lensing.App;

public partial class App : System.Windows.Application
{
    public static Settings Config { get; private set; } = new();
    // Single source: <Version> in Lensing.App.csproj (VERSION is synced by hand).
    public static string Version { get; } =
        typeof(App).Assembly.GetName().Version is { } v ? v.ToString(3) : "0.0.0";
    public static string VersionLabel { get; } = "v" + Version;
    public static string AppDir => AppContext.BaseDirectory;
    public static DownloadManager Manager { get; private set; } = null!;
    public static ApiServer Api { get; private set; } = null!;
    public static MainWindow? Shell { get; private set; }

    private static Mutex? _mutex;
    private static bool _configLoaded;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // 1.1.3 的软件渲染是压缩单文件白屏的兜底，但滚动会明显发涩。
        // 现在安装包本身已是未压缩单文件，默认恢复硬件渲染（WPF 会自动退回
        // Tier 0）；个别机器遇到白屏可设 LENSING_SOFTWARE_RENDER=1 强制软件渲染。
        if (Environment.GetEnvironmentVariable("LENSING_SOFTWARE_RENDER") == "1")
        {
            System.Windows.Media.RenderOptions.ProcessRenderMode =
                System.Windows.Interop.RenderMode.SoftwareOnly;
        }
        Log("start pid=" + Environment.ProcessId);
        Log("render tier=" + (System.Windows.Media.RenderCapability.Tier >> 16) +
            " mode=" + System.Windows.Media.RenderOptions.ProcessRenderMode +
            " scrollDebug=" + (Environment.GetEnvironmentVariable("LENSING_SCROLL_DEBUG") == "1"));

        DispatcherUnhandledException += (_, ex) =>
        {
            Log("dispatcher: " + ex.Exception);
            MessageBox.Show(ex.Exception.Message, "Lensing", MessageBoxButton.OK, MessageBoxImage.Error);
            ex.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => Log("domain: " + ex.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, ex) =>
        {
            Log("task: " + ex.Exception);
            ex.SetObserved();
        };

        bool hostMode = e.Args.Any(a => a == "--native-host") ||
                        (e.Args.Length > 0 &&
                         e.Args[0].StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase));
        if (hostMode)
        {
            NativeHost.Run();
            Shutdown();
            return;
        }

        _mutex = new Mutex(true, "LensingAppGUI", out bool created);
        if (!created)
        {
            NativeHost.ActivateExisting();
            Shutdown();
            return;
        }

        Config = Settings.Load();
        _configLoaded = true;
        ApplicationThemeManager.Apply(ApplicationTheme.Light);
        NativeHost.Register();

        Manager = new DownloadManager();
        Manager.Load();
        Api = new ApiServer(Manager);
        if (Config.ApiEnabled) StartApi();

        ShutdownMode = ShutdownMode.OnMainWindowClose;
        Shell = new MainWindow();
        Shell.Show();
    }

    public static void StartApi()
    {
        if (Api == null) return;
        bool ok = Api.Start(Config.Port, Config.ApiToken);
        if (!ok) Log("api start failed on port " + Config.Port + ": " + Api.LastError);
    }

    public static void ApplySettings(Settings settings)
    {
        Config = settings;
        try { Config.Save(); } catch (Exception ex) { Log("settings save: " + ex.Message); }
        if (Api == null) return;
        if (Config.ApiEnabled)
        {
            if (!Api.Running || Api.Port != Config.Port || Api.Token != Config.ApiToken)
                StartApi();
        }
        else
        {
            Api.Stop();
        }
    }

    public static void Log(string message)
    {
        try
        {
            File.AppendAllText(Path.Combine(AppDir, "app.log"),
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + message + Environment.NewLine);
        }
        catch
        {
            // logging is best-effort
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_configLoaded)
        {
            try { Shell?.ShutdownEngine(); } catch { }
            try { Manager?.SaveNow(); } catch { }
            try { Config.Save(); } catch { }
        }
        try { _mutex?.ReleaseMutex(); } catch { }
        base.OnExit(e);
    }
}
