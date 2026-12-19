using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Lensing.App;

public partial class SettingsWindow : Window
{
    private readonly ScrollSmoother _smoother;
    private readonly ScrollBarFeel _feel;
    private readonly ScrollSmoother _langSmoother;
    private readonly ScrollBarFeel _langFeel;
    private readonly List<string> _langCodes = new();
    private int _langSelected;
    private bool _ytdlpBusy;
    private YtDlpInfo? _ytdlpInfo;

    private sealed class LangOption
    {
        public int Index { get; init; }
        public string Name { get; init; } = "";
        public Brush Foreground { get; init; } = Brushes.Black;
        public Visibility CheckVisibility { get; init; }
    }

    public Settings Settings { get; }

    public SettingsWindow(Settings settings)
    {
        InitializeComponent();
        _smoother = new ScrollSmoother(Scroll, 48);
        _feel = new ScrollBarFeel(Scroll);
        // 语言列表在弹层里单独平滑滚动，滚轮和滚动条手感与其他列表一致。
        _langSmoother = new ScrollSmoother(LangListScroll, 44);
        _langFeel = new ScrollBarFeel(LangListScroll);
        Scroll.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(Scroll_ScrollChanged));
        PreviewMouseWheel += Window_PreviewMouseWheel;
        PreviewKeyDown += Window_PreviewKeyDown;
        Deactivated += (_, _) => CloseLangPopup();
        Settings = settings;
        DirBox.Text = settings.Dir;
        ThreadsBox.Text = Math.Clamp(settings.Threads, DownloadLimits.MinThreads, DownloadLimits.MaxThreads).ToString();
        ConcurrentBox.Text = Math.Clamp(settings.MaxConcurrent, 1, 8).ToString();
        LimitBox.Text = Math.Max(0, settings.LimitKiB).ToString();
        ProxyBox.Text = settings.Proxy;
        ResolverBox.Text = settings.Resolver;
        ExtractorBox.Text = settings.Extractor;
        ApiCheck.IsChecked = settings.ApiEnabled;
        PortBox.Text = settings.Port.ToString();
        TokenBox.Text = settings.ApiToken;
        ClipboardCheck.IsChecked = settings.ClipboardWatch;
        CloseToTrayCheck.IsChecked = settings.CloseToTray;
        NotifyCheck.IsChecked = settings.NotifyDone;
        AutoFinalizeCheck.IsChecked = settings.AutoFinalizeMedia;
        AutoStartCheck.IsChecked = settings.AutoStart;
        AutoCategoryCheck.IsChecked = settings.AutoCategorize;
        CategoryRulesBox.Text = string.IsNullOrWhiteSpace(settings.CategoryRules)
            ? Categories.DefaultRules.TrimEnd()
            : settings.CategoryRules;
        FillLanguages(settings.Lang);
        // 翻译扫描会把开关文字当成静态文本翻成译名（如 zh-TW 把「简体中文」写成「簡體中文」）；
        // 在它之后恢复成语言本名，与列表行保持一致；随后检测 yt-dlp 状态。
        Loaded += async (_, _) =>
        {
            UpdateLangDisplay();
            await RefreshYtDlpAsync();
        };
    }

    private void FillLanguages(string? lang)
    {
        string value = (lang ?? "auto").Trim();
        _langCodes.Clear();
        _langCodes.Add("auto");
        foreach (Loc.Choice choice in Loc.Choices)
            _langCodes.Add(choice.Code);
        int index = _langCodes.FindIndex(c =>
            string.Equals(c, value, StringComparison.OrdinalIgnoreCase));
        _langSelected = index >= 0 ? index : 0;
        UpdateLangDisplay();
    }

    private string LangNameAt(int index) =>
        index <= 0
            ? Loc.T("跟随系统") + " · " + Loc.SystemChoiceName
            : Loc.Choices[index - 1].Name;

    private void UpdateLangDisplay() => LangToggle.Content = LangNameAt(_langSelected);

    private void LangToggle_Click(object sender, RoutedEventArgs e)
    {
        // ToggleButton 在触发 Click 前已经翻转 IsChecked，用它判断这次是开还是关：
        // 弹层开着时点开关，StaysOpen=False 会先因按下在弹层外把弹层收起，
        // 这次 Click 的 IsChecked 已是 false，正好当成「关」处理，不会又打开。
        if (LangToggle.IsChecked == true)
        {
            if (!LangPopup.IsOpen) OpenLangPopup();
        }
        else
        {
            CloseLangPopup();
        }
    }

    private void CloseLangPopup()
    {
        if (LangPopup.IsOpen) LangPopup.IsOpen = false;
        LangToggle.IsChecked = false;
    }

    private void OpenLangPopup()
    {
        var options = new List<LangOption>();
        var normal = new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2B));
        var accent = new SolidColorBrush(Color.FromRgb(0x00, 0x67, 0xC0));
        for (int i = 0; i < _langCodes.Count; i++)
        {
            bool current = i == _langSelected;
            options.Add(new LangOption
            {
                Index = i,
                Name = LangNameAt(i),
                Foreground = current ? accent : normal,
                CheckVisibility = current ? Visibility.Visible : Visibility.Collapsed
            });
        }
        LangList.ItemsSource = options;
        // 弹层内容不在窗口的可视树里，ElementName 绑定取不到目标，这里直接按开关按钮定位/定宽。
        LangPopup.PlacementTarget = LangToggle;
        LangPopup.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        LangPopup.HorizontalOffset = 0;
        LangPopup.VerticalOffset = 0;
        LangPopupCard.Width = LangToggle.ActualWidth;
        LangPopupCard.MinWidth = LangToggle.ActualWidth;
        // 默认向下展开；下方屏幕空间不够时压低列表高度（内部滚动），
        // 否则 WPF 会把整个弹层挪到开关上方盖住它。
        var dpi = VisualTreeHelper.GetDpi(this);
        double bottomDip = LangToggle.PointToScreen(new Point(0, LangToggle.ActualHeight)).Y / dpi.DpiScaleY;
        double room = SystemParameters.WorkArea.Bottom - bottomDip - 16;
        LangListScroll.MaxHeight = Math.Clamp(room, 120, 452);
        if (!LangPopup.IsOpen) LangPopup.IsOpen = true;
        // 打开后把当前语言滚到可见位置（和普通下拉框一致）。
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!LangPopup.IsOpen) return;
            const double row = 36;
            double top = _langSelected * row;
            double view = LangListScroll.ViewportHeight;
            double target = LangListScroll.VerticalOffset;
            if (top < target) target = top;
            else if (top + row > target + view) target = top + row - view;
            LangListScroll.ScrollToVerticalOffset(Math.Clamp(target, 0, LangListScroll.ScrollableHeight));
        }));
    }

    private void LangPopup_Closed(object? sender, EventArgs e) => LangToggle.IsChecked = false;

    private void LangItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is int index && index >= 0 && index < _langCodes.Count)
        {
            _langSelected = index;
            UpdateLangDisplay();
        }
        CloseLangPopup();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && LangPopup.IsOpen)
        {
            CloseLangPopup();
            LangToggle.Focus();
            e.Handled = true;
        }
    }

    private void Scroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // 弹层不会跟随 ScrollViewer 滚动；设置页自己滚动时收起语言下拉框，避免与控件错位。
        if (ReferenceEquals(e.OriginalSource, Scroll) && Math.Abs(e.VerticalChange) > 0.01 && LangPopup.IsOpen)
            CloseLangPopup();
    }

    private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        // 弹层打开时鼠标滑到框外滚轮，仍然滚语言列表，不去滚后面的设置页。
        if (LangPopup.IsOpen && LangListScroll.ScrollableHeight > 0)
        {
            _langSmoother.Wheel(e.Delta);
            e.Handled = true;
        }
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.FolderBrowserDialog();
        dialog.Description = Loc.T("选择保存目录");
        dialog.SelectedPath = DirBox.Text;
        dialog.ShowNewFolderButton = true;
        if (dialog.ShowDialog() == Forms.DialogResult.OK)
            DirBox.Text = dialog.SelectedPath;
    }

    private void Generate_Click(object sender, RoutedEventArgs e)
    {
        TokenBox.Text = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;
        string dir = DirBox.Text.Trim();
        if (dir.Length == 0)
        {
            ShowError("保存目录不能为空。");
            return;
        }
        try
        {
            dir = Path.GetFullPath(dir);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        }
        catch (Exception ex)
        {
            ShowError(Loc.F("保存目录不可用：{0}", ex.Message));
            return;
        }

        if (!int.TryParse(ThreadsBox.Text.Trim(), out int threads) || threads < DownloadLimits.MinThreads || threads > DownloadLimits.MaxThreads)
        {
            ShowError(Loc.T("每任务连接数需要在 1 到 64 之间。"));
            return;
        }
        if (!int.TryParse(ConcurrentBox.Text.Trim(), out int concurrent) || concurrent < 1 || concurrent > 8)
        {
            ShowError(Loc.T("同时下载任务数需要在 1 到 8 之间。"));
            return;
        }
        if (!long.TryParse(LimitBox.Text.Trim(), out long limit) || limit < 0)
        {
            ShowError(Loc.T("限速需要是 0 或正整数（KiB/s）。"));
            return;
        }
        int port = Settings.Port;
        if (ApiCheck.IsChecked == true)
        {
            if (!int.TryParse(PortBox.Text.Trim(), out port) || port < 1 || port > 65535)
            {
                ShowError(Loc.T("API 端口需要在 1 到 65535 之间。"));
                return;
            }
        }
        else if (int.TryParse(PortBox.Text.Trim(), out int parsedPort) && parsedPort >= 1 && parsedPort <= 65535)
        {
            port = parsedPort;
        }

        string proxy = ProxyBox.Text.Trim();
        if (proxy.Length > 0)
        {
            string spec = proxy.Contains("://", StringComparison.Ordinal) ? proxy : "http://" + proxy;
            if (!Uri.TryCreate(spec, UriKind.Absolute, out _))
            {
                ShowError(Loc.T("代理地址格式不正确。"));
                return;
            }
        }

        string categoryRules = CategoryRulesBox.Text.Replace("\r\n", "\n").Trim();
        if (categoryRules.Length > 0 && !Categories.TryValidateRules(categoryRules, out int badLine, out bool badFolder))
        {
            if (badLine == 0)
            {
                categoryRules = ""; // 只有注释/空行：按内置默认规则处理
            }
            else
            {
                ShowError(badFolder
                    ? Loc.F("分类规则第 {0} 行的文件夹名不可用。", badLine)
                    : Loc.F("分类规则第 {0} 行格式不正确（应为 文件夹: 规则1, 规则2）。", badLine));
                return;
            }
        }

        Settings.Dir = dir;
        Settings.Threads = threads;
        Settings.MaxConcurrent = concurrent;
        Settings.LimitKiB = limit;
        Settings.Proxy = proxy;
        Settings.Resolver = ResolverBox.Text.Trim();
        Settings.Extractor = ExtractorBox.Text.Trim();
        Settings.ApiEnabled = ApiCheck.IsChecked == true;
        Settings.Port = port;
        Settings.ApiToken = TokenBox.Text.Trim();
        Settings.ClipboardWatch = ClipboardCheck.IsChecked == true;
        Settings.CloseToTray = CloseToTrayCheck.IsChecked == true;
        Settings.NotifyDone = NotifyCheck.IsChecked == true;
        Settings.AutoFinalizeMedia = AutoFinalizeCheck.IsChecked == true;
        Settings.AutoStart = AutoStartCheck.IsChecked == true;
        Settings.AutoCategorize = AutoCategoryCheck.IsChecked == true;
        Settings.CategoryRules = categoryRules;
        Settings.Lang = _langSelected >= 0 && _langSelected < _langCodes.Count
            ? _langCodes[_langSelected]
            : "auto";
        DialogResult = true;
    }

    private void Diag_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string path = Diagnostics.Export();
            var dialog = new MessageDialog(
                Loc.F("诊断包已导出：{0}", path) + "\n\n" +
                Loc.T("可把它发给开发者排查问题；已自动隐藏令牌、Cookie、密码与链接查询参数。"),
                "打开所在文件夹", "关闭", "\uE838") { Owner = this };
            if (dialog.ShowDialog() == true)
            {
                try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"")
                    {
                        UseShellExecute = true
                    });
                }
                catch
                {
                    // opening Explorer is optional
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("diag", "export failed: " + ex.Message, ex);
            ShowError(Loc.F("导出诊断包失败：{0}", ex.Message));
        }
    }

    private async Task RefreshYtDlpAsync()
    {
        YtDlpStatus.Text = Loc.T("正在检测 yt-dlp…");
        InstallYtDlpButton.Content = Loc.T(File.Exists(YtDlp.ManagedPath) ? "更新 yt-dlp" : "安装 yt-dlp");
        YtDlpInfo? info = null;
        try { info = await Task.Run(() => YtDlp.ProbeAsync()); } catch { }
        if (!IsLoaded) return;
        _ytdlpInfo = info;
        if (info == null)
            YtDlpStatus.Text = Loc.T("未找到 yt-dlp：点右侧按钮一键下载官方 yt-dlp.exe 到程序目录（不需要 Python）。");
        else
            YtDlpStatus.Text = Loc.F("已找到 yt-dlp {0}（{1}）", info.Version, info.Source);
    }

    private async void InstallYtDlp_Click(object sender, RoutedEventArgs e)
    {
        if (_ytdlpBusy) return;
        _ytdlpBusy = true;
        InstallYtDlpButton.IsEnabled = false;
        ErrorText.Visibility = Visibility.Collapsed;
        YtDlpStatus.Text = Loc.T("正在下载 yt-dlp…");
        try
        {
            var (ok, version, error) = await Task.Run(() => YtDlp.InstallOrUpdateAsync());
            if (!IsLoaded) return;
            if (ok)
            {
                _ytdlpInfo = new YtDlpInfo(version, "app");
                YtDlpStatus.Text = Loc.F("yt-dlp 已就绪：{0}", version);
                InstallYtDlpButton.Content = Loc.T("更新 yt-dlp");
            }
            else
            {
                ShowError(Loc.F("安装失败：{0}", error));
                if (_ytdlpInfo == null)
                    YtDlpStatus.Text = Loc.T("未找到 yt-dlp：点右侧按钮一键下载官方 yt-dlp.exe 到程序目录（不需要 Python）。");
                else
                    YtDlpStatus.Text = Loc.F("已找到 yt-dlp {0}（{1}）", _ytdlpInfo.Version, _ytdlpInfo.Source);
            }
        }
        finally
        {
            _ytdlpBusy = false;
            if (IsLoaded) InstallYtDlpButton.IsEnabled = true;
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = Loc.T(message);
        ErrorText.Visibility = Visibility.Visible;
    }
}
