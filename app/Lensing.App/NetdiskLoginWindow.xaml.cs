using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace Lensing.App;

public partial class NetdiskLoginWindow : Wpf.Ui.Controls.FluentWindow
{
    private static readonly HashSet<string> AutoCaptureServices = new(StringComparer.OrdinalIgnoreCase)
    {
        "aliyun", "115", "baidu", "xunlei", "139", "tianyi"
    };

    private readonly string _service;
    private readonly string _url;
    private DispatcherTimer? _autoTimer;
    private string _autoBaseline = "";
    private string _lastAutoSaved = "";
    private bool _ready;
    private bool _baselineReady;
    private bool _capturing;
    private bool _finished;
    private bool _closed;

    private static readonly Dictionary<string, string> LoginUrls = new(StringComparer.OrdinalIgnoreCase)
    {
        ["quark"] = "https://pan.quark.cn/",
        ["uc"] = "https://drive.uc.cn/",
        ["baidu"] = "https://pan.baidu.com/",
        ["aliyun"] = "https://www.alipan.com/",
        ["115"] = "https://115.com/",
        ["123pan"] = "https://www.123pan.com/",
        ["xunlei"] = "https://pan.xunlei.com/",
        ["139"] = "https://yun.139.com/m/#/login",
        ["lanzou"] = "https://www.lanzou.com/",
        ["tianyi"] = "https://cloud.189.cn/web/login.html",
    };

    public NetdiskLoginWindow(string service, string serviceName)
    {
        InitializeComponent();
        _service = service;
        _url = LoginUrls.TryGetValue(service, out var url) ? url : "https://www.baidu.com/";
        TitleText.Text = Loc.F("登录 {0}", Loc.T(serviceName));
        TitleBarControl.Title = Loc.T("登录网盘");
        Loaded += async (_, _) => await InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        try
        {
            string dataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Lensing", "WebView2");
            Directory.CreateDirectory(dataDir);
            var env = await CoreWebView2Environment.CreateAsync(null, dataDir);
            if (_closed) return;
            await LoginView.EnsureCoreWebView2Async(env);
            if (_closed) return;
            if (_service == "139")
            {
                // 139 的 PC 版 SPA 在 WebView 里会环境检测空白，移动版登录页需要移动 UA。
                LoginView.CoreWebView2.Settings.UserAgent =
                    "Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 " +
                    "(KHTML, like Gecko) Chrome/150.0.0.0 Mobile Safari/537.36";
            }
            LoginView.CoreWebView2.NavigationCompleted += async (_, _) =>
            {
                if (!_finished)
                    StatusText.Text = Loc.T("请在这个页面里完成登录，然后点「完成登录」。");
                if (!_baselineReady)
                {
                    _baselineReady = true;
                    try { _autoBaseline = await CaptureCredentialAsync(false); }
                    catch { }
                }
            };
            if (_closed) return;
            LoginView.CoreWebView2.Navigate(_url);
            _ready = true;
            if (_closed) return;
            if (AutoCaptureServices.Contains(_service))
            {
                _autoTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
                _autoTimer.Tick += AutoCheck_Tick;
                _autoTimer.Start();
            }
        }
        catch (Exception ex)
        {
            if (_closed) return;
            StatusText.Text = Loc.T("WebView2 初始化失败：") + ex.Message;
            DoneButton.IsEnabled = false;
            var prompt = new MessageDialog(
                Loc.T("没有找到可用的 WebView2 运行时（Edge 通常自带）。\n" +
                      "请安装 Microsoft Edge WebView2 Runtime 后重试。\n\n") + ex.Message,
                "关闭", null, "\uE7BA") { Owner = this };
            prompt.ShowDialog();
        }
    }

    private async void Done_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        DoneButton.IsEnabled = false;
        StatusText.Text = Loc.T("正在读取登录态…");
        try
        {
            string credential = await CaptureCredentialAsync(true);
            if (credential.Length == 0)
            {
                StatusText.Text = Loc.T("还没有读到登录态：请先在页面里登录，再点一次「完成登录」。");
                return;
            }
            App.Config.SetNetdiskCookie(_service, credential);
            App.Config.Save();
            StatusText.Text = Loc.F("已保存登录态（{0} 字符）。", credential.Length);
            _finished = true;
            DialogResult = true;
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.T("读取登录态失败：") + ex.Message;
        }
        finally
        {
            DoneButton.IsEnabled = true;
        }
    }

    private async Task<string> CaptureCredentialAsync(bool allowNavigate = true)
    {
        if (LoginView.CoreWebView2 == null) return "";

        if (_service == "aliyun")
        {
            if (!(LoginView.Source?.Host ?? "").Contains("alipan.com", StringComparison.OrdinalIgnoreCase))
            {
                if (!allowNavigate) return "";
                LoginView.CoreWebView2.Navigate("https://www.alipan.com/");
                await WaitNavigationAsync(TimeSpan.FromSeconds(10));
            }
            string raw = await LoginView.CoreWebView2.ExecuteScriptAsync("localStorage.getItem('token')");
            string token = "";
            try
            {
                token = JsonSerializer.Deserialize<string>(raw) ?? "";
            }
            catch
            {
                token = "";
            }
            if (token.Length > 20 && token.Contains("access_token", StringComparison.Ordinal))
                return token;
            // 阿里云盘只认 localStorage 里的 token（含 refresh_token）；读不到就当作还没登录成功，
            // 不能退回去保存普通 Cookie，否则会把已经有效的 token 覆盖成无法解析的 Cookie。
            return "";
        }

        string xunleiAuth = "";
        string xunleiRefresh = "";
        if (_service == "xunlei")
        {
            string rawAuth = await LoginView.CoreWebView2.ExecuteScriptAsync(@"(() => {
                for (let i = 0; i < localStorage.length; i++) {
                    const key = localStorage.key(i);
                    if (!key || !key.startsWith('credentials_')) continue;
                    try {
                        const value = JSON.parse(localStorage.getItem(key) || '{}');
                        if (value && value.access_token) {
                            const type = value.token_type || 'Bearer';
                            return [type + ' ' + value.access_token, value.refresh_token || ''];
                        }
                    } catch (e) {}
                }
                return ['', ''];
            })()");
            try
            {
                string[] pair = JsonSerializer.Deserialize<string[]>(rawAuth) ?? Array.Empty<string>();
                xunleiAuth = pair.Length > 0 ? pair[0] : "";
                xunleiRefresh = pair.Length > 1 ? pair[1] : "";
            }
            catch
            {
                xunleiAuth = "";
                xunleiRefresh = "";
            }
            if (xunleiAuth.Length < 20)
                return "";
        }

        if (_service == "139")
        {
            var merged = new List<CoreWebView2Cookie>();
            foreach (string domain in new[] { "https://mail.10086.cn/", "https://yun.139.com/" })
            {
                var list = await LoginView.CoreWebView2.CookieManager.GetCookiesAsync(domain);
                foreach (var cookie in list)
                    if (!merged.Any(c => string.Equals(c.Name, cookie.Name, StringComparison.OrdinalIgnoreCase)))
                        merged.Add(cookie);
            }
            bool hasAuth = merged.Any(c => string.Equals(c.Name, "authorization", StringComparison.OrdinalIgnoreCase) &&
                                           !string.IsNullOrEmpty(c.Value));
            bool hasFast = merged.Any(c => c.Name == "Os_SSo_Sid" && !string.IsNullOrEmpty(c.Value)) &&
                           merged.Any(c => c.Name == "RMKEY" && !string.IsNullOrEmpty(c.Value));
            if (!hasAuth && !hasFast) return "";
            return string.Join("; ", merged.Select(c => c.Name + "=" + c.Value));
        }

        var cookies = await LoginView.CoreWebView2.CookieManager.GetCookiesAsync(_url);
        string header = string.Join("; ", cookies.Select(c => c.Name + "=" + c.Value));
        if (_service == "tianyi" &&
            !cookies.Any(c => string.Equals(c.Name, "COOKIE_LOGIN_USER", StringComparison.OrdinalIgnoreCase) &&
                              !string.IsNullOrEmpty(c.Value)))
        {
            return "";
        }
        if (_service == "xunlei")
        {
            if (header.Length == 0) return "";
            return JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["cookie"] = header,
                ["authorization"] = xunleiAuth,
                ["refresh_token"] = xunleiRefresh,
            });
        }
        if (_service == "115" &&
            !cookies.Any(c => string.Equals(c.Name, "UID", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(c.Name, "SEID", StringComparison.OrdinalIgnoreCase)))
        {
            return "";
        }
        if (_service == "baidu" &&
            !cookies.Any(c => string.Equals(c.Name, "BDUSS", StringComparison.OrdinalIgnoreCase)))
        {
            return "";
        }
        return header;
    }

    private async Task WaitNavigationAsync(TimeSpan timeout)
    {
        if (LoginView.CoreWebView2 == null) return;
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(object? s, CoreWebView2NavigationCompletedEventArgs e)
        {
            LoginView.CoreWebView2.NavigationCompleted -= Handler;
            tcs.TrySetResult(e.IsSuccess);
        }
        LoginView.CoreWebView2.NavigationCompleted += Handler;
        try { await Task.WhenAny(tcs.Task, Task.Delay(timeout)); }
        finally { LoginView.CoreWebView2.NavigationCompleted -= Handler; }
    }

    private async void AutoCheck_Tick(object? sender, EventArgs e)
    {
        if (_finished || _capturing || !_ready || !_baselineReady) return;
        _capturing = true;
        try
        {
            string credential = await CaptureCredentialAsync(false);
            if (credential.Length == 0 || _finished) return;
            if (string.Equals(credential, _autoBaseline, StringComparison.Ordinal)) return;
            if (string.Equals(credential, _lastAutoSaved, StringComparison.Ordinal)) return;
            _lastAutoSaved = credential;
            App.Config.SetNetdiskCookie(_service, credential);
            App.Config.Save();
            StatusText.Text = Loc.F("已保存登录态（{0} 字符）。", credential.Length);
            _finished = true;
            await Task.Delay(900);
            if (!_closed)
            {
                try { DialogResult = true; } catch { }
            }
        }
        catch
        {
            // 页面跳转中/脚本执行失败时下一轮再试
        }
        finally
        {
            _capturing = false;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _finished = true;
        DialogResult = false;
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        if (_autoTimer != null)
        {
            _autoTimer.Stop();
            _autoTimer.Tick -= AutoCheck_Tick;
        }
        try { LoginView.Dispose(); } catch { }
        base.OnClosed(e);
    }
}
