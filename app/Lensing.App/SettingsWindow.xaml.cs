using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using Forms = System.Windows.Forms;

namespace Lensing.App;

public partial class SettingsWindow : Window
{
    private readonly ScrollSmoother _smoother;
    private readonly ScrollBarFeel _feel;
    private readonly List<string> _langCodes = new();

    public Settings Settings { get; }

    public SettingsWindow(Settings settings)
    {
        InitializeComponent();
        _smoother = new ScrollSmoother(Scroll, 48);
        _feel = new ScrollBarFeel(Scroll, _smoother);
        Scroll.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(Scroll_ScrollChanged));
        PreviewMouseWheel += Window_PreviewMouseWheel;
        Settings = settings;
        DirBox.Text = settings.Dir;
        ThreadsBox.Text = Math.Clamp(settings.Threads, 1, 32).ToString();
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
        AutoStartCheck.IsChecked = settings.AutoStart;
        FillLanguages(settings.Lang);
    }

    private void FillLanguages(string? lang)
    {
        string value = (lang ?? "auto").Trim();
        _langCodes.Clear();
        LangCombo.Items.Clear();
        _langCodes.Add("auto");
        LangCombo.Items.Add(Loc.T("跟随系统") + " · " + Loc.SystemChoiceName);
        foreach (Loc.Choice choice in Loc.Choices)
        {
            _langCodes.Add(choice.Code);
            LangCombo.Items.Add(choice.Name);
        }
        int index = _langCodes.FindIndex(c =>
            string.Equals(c, value, StringComparison.OrdinalIgnoreCase));
        LangCombo.SelectedIndex = index >= 0 ? index : 0;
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

    private void Scroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // 弹层不会跟随 ScrollViewer 滚动；设置页滚动时直接收起语言下拉框，避免与控件错位。
        if (e.VerticalChange != 0 && LangCombo.IsDropDownOpen)
            LangCombo.IsDropDownOpen = false;
    }

    private void LangList_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        ScrollLangList(e);
    }

    private void Window_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        // 弹层里的滚轮事件有时会穿透到后面的设置页；窗口级兜底，下拉打开时只滚语言列表并吃掉滚轮。
        if (LangCombo.IsDropDownOpen)
            ScrollLangList(e);
    }

    private void ScrollLangList(System.Windows.Input.MouseWheelEventArgs e)
    {
        if (LangCombo.Template?.FindName("LangListScroll", LangCombo) is ScrollViewer sv && sv.ScrollableHeight > 0)
        {
            double step = 68.0 * (e.Delta / 120.0);
            sv.ScrollToVerticalOffset(Math.Clamp(sv.VerticalOffset - step, 0, sv.ScrollableHeight));
        }
        e.Handled = true;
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

        if (!int.TryParse(ThreadsBox.Text.Trim(), out int threads) || threads < 1 || threads > 32)
        {
            ShowError(Loc.T("每任务连接数需要在 1 到 32 之间。"));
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
        if (!int.TryParse(PortBox.Text.Trim(), out int port) || port < 1 || port > 65535)
        {
            ShowError(Loc.T("API 端口需要在 1 到 65535 之间。"));
            return;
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
        Settings.AutoStart = AutoStartCheck.IsChecked == true;
        int langIndex = LangCombo.SelectedIndex;
        Settings.Lang = langIndex >= 0 && langIndex < _langCodes.Count
            ? _langCodes[langIndex]
            : "auto";
        DialogResult = true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = Loc.T(message);
        ErrorText.Visibility = Visibility.Visible;
    }
}
