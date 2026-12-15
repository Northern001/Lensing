using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Lensing.App;

public sealed class CloudRow
{
    public bool IsDir { get; set; }
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public string SizeText => IsDir ? "" : (Size > 0 ? Fmt.Bytes(Size) : "");
    public string ModifiedText { get; set; } = "";
    public string Icon => IsDir ? "\uE8B7" : "\uE7C3";
}

public partial class CloudFilesWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly ObservableCollection<CloudRow> _rows = new();
    private readonly Stack<(string Id, string Name)> _stack = new();
    private static readonly string[] SupportedServices = { "aliyun", "115", "baidu", "xunlei", "139", "tianyi" };
    private string _service = "aliyun";
    private bool _ready;
    private bool _busy;
    private bool _rebuilding;

    public CloudFilesWindow()
    {
        InitializeComponent();
        TitleBarControl.Title = Loc.T("网盘文件");
        List.ItemsSource = _rows;
        PopulateServices();
        _stack.Push(("", "根目录"));
        Loaded += async (_, _) => { _ready = true; await LoadAsync(); };
    }

    private static string ServiceName(string key) =>
        Loc.T(PanServices.All.FirstOrDefault(s => s.Key == key)?.Name ?? key);

    private void PopulateServices(string? selectKey = null)
    {
        _rebuilding = true;
        ServiceBox.Items.Clear();
        ComboBoxItem? firstLogged = null;
        ComboBoxItem? firstAny = null;
        ComboBoxItem? wanted = null;
        foreach (var key in SupportedServices)
        {
            string label = ServiceName(key);
            bool loggedIn = App.Config.NetdiskCookies.TryGetValue(key, out var saved)
                            && !string.IsNullOrWhiteSpace(saved);
            var item = new ComboBoxItem
            {
                Content = loggedIn ? label : label + Loc.T("（未登录）"),
                Tag = key
            };
            ServiceBox.Items.Add(item);
            if (loggedIn && firstLogged == null) firstLogged = item;
            if (firstAny == null) firstAny = item;
            if (string.Equals(key, selectKey, StringComparison.OrdinalIgnoreCase)) wanted = item;
        }
        var pick = wanted ?? firstLogged ?? firstAny;
        if (pick != null)
        {
            _service = (string)pick.Tag!;
            ServiceBox.SelectedItem = pick;
        }
        _rebuilding = false;
    }

    private async void Accounts_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new NetdiskAccountsWindow(App.Config.NetdiskCookies) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        App.Config.NetdiskCookies = new Dictionary<string, string>(dialog.Cookies, StringComparer.OrdinalIgnoreCase);
        try { App.Config.Save(); } catch (Exception ex) { App.Log("accounts save: " + ex.Message); }
        _stack.Clear();
        _stack.Push(("", "根目录"));
        PopulateServices(_service);
        await LoadAsync();
    }

    private string Cookie() =>
        App.Config.NetdiskCookies.TryGetValue(_service, out var c) ? c : "";

    private void SetStatus(string text, bool error = false)
    {
        StatusText.Text = text;
        StatusText.Foreground = new SolidColorBrush(error
            ? Color.FromRgb(0xD1, 0x34, 0x38)
            : Color.FromRgb(0x6B, 0x6B, 0x6B));
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        ServiceBox.IsEnabled = !busy;
        UpButton.IsEnabled = !busy && _stack.Count > 1;
        RefreshButton.IsEnabled = !busy;
        UpdateSelectionButtons();
    }

    private void UpdateSelectionButtons()
    {
        if (!_ready) return;
        var rows = List.SelectedItems.OfType<CloudRow>().ToList();
        DeleteButton.IsEnabled = !_busy && rows.Count > 0;
        DownloadButton.IsEnabled = !_busy && rows.Any(r => !r.IsDir);
    }

    private async Task LoadAsync()
    {
        if (!_ready || _busy) return;
        var current = _stack.Peek();
        PathText.Text = string.Join(" / ", _stack.Reverse().Select(x => x.Name));
        string cookie = Cookie();
        if (cookie.Length == 0)
        {
            _rows.Clear();
            EmptyPanel.Visibility = Visibility.Collapsed;
            SetStatus("还没有登录" + ServiceName(_service) + "：请点右上角「管理网盘登录…」登录。", true);
            SetBusy(false);
            return;
        }
        string command = Resolver.Command();
        if (command.Length == 0)
        {
            EmptyPanel.Visibility = Visibility.Collapsed;
            SetStatus("还没有配置网盘解析器。", true);
            return;
        }
        SetBusy(true);
        SetStatus("正在读取…");
        try
        {
            var (ok, error, entries) = await Resolver.CloudListAsync(
                command, _service, current.Id, cookie, CancellationToken.None);
            if (!ok)
            {
                _rows.Clear();
                EmptyPanel.Visibility = Visibility.Collapsed;
                SetStatus("读取失败：" + error, true);
                return;
            }
            _rows.Clear();
            foreach (var e in entries
                         .OrderByDescending(x => x.IsDir)
                         .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                _rows.Add(new CloudRow
                {
                    IsDir = e.IsDir,
                    Id = e.Id,
                    Name = e.Name,
                    Size = e.Size,
                    ModifiedText = FormatTime(e.Modified)
                });
            }
            EmptyPanel.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            SetStatus($"共 {_rows.Count} 项" + (current.Id.Length > 0 ? " · 双击文件夹进入" : ""));
        }
        catch (Exception ex)
        {
            _rows.Clear();
            EmptyPanel.Visibility = Visibility.Collapsed;
            SetStatus("读取失败：" + ex.Message, true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private static string FormatTime(string raw)
    {
        if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
            return t.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        return raw;
    }

    private async void Service_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _rebuilding) return;
        if (ServiceBox.SelectedItem is ComboBoxItem item && item.Tag is string service)
        {
            if (service == _service) return;
            _service = service;
            _stack.Clear();
            _stack.Push(("", "根目录"));
            await LoadAsync();
        }
    }

    private async void Up_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _stack.Count <= 1) return;
        _stack.Pop();
        await LoadAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        await LoadAsync();
    }

    private async void List_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_busy) return;
        if (List.SelectedItem is CloudRow row && row.IsDir)
        {
            _stack.Push((row.Id, row.Name));
            await LoadAsync();
        }
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelectionButtons();

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var rows = List.SelectedItems.OfType<CloudRow>().Where(r => !r.IsDir).ToList();
        if (rows.Count == 0)
        {
            SetStatus("请选择要下载的文件（文件夹请双击进入后再选择）", true);
            return;
        }
        string command = Resolver.Command();
        string cookie = Cookie();
        int ok = 0;
        int fail = 0;
        string lastError = "";
        SetBusy(true);
        SetStatus("正在换取下载直链…");
        try
        {
            foreach (var row in rows)
            {
                try
                {
                    var resolved = await Resolver.CloudDirectAsync(
                        command, _service, row.Id, row.Name, row.Size, cookie, CancellationToken.None);
                    if (!resolved.Handled || resolved.Files.Count == 0)
                    {
                        fail++;
                        lastError = string.IsNullOrWhiteSpace(resolved.Error)
                            ? "解析器没有返回下载直链" : resolved.Error;
                        continue;
                    }
                    var file = resolved.Files[0];
                    string name = DownloadEngine.CleanFileName(
                        file.FileName.Length > 0 ? file.FileName : row.Name);
                    App.Manager.Add(new TaskRequest
                    {
                        Url = file.Url,
                        Dir = App.Config.Dir,
                        Name = name,
                        Threads = App.Config.Threads,
                        UserAgent = file.UserAgent,
                        Referer = file.Referer,
                        Cookie = file.Cookie,
                        ExplicitName = true,
                        Start = true
                    });
                    ok++;
                }
                catch (Exception ex)
                {
                    fail++;
                    lastError = ex.Message;
                }
            }
        }
        finally
        {
            SetBusy(false);
        }
        if (fail == 0)
            SetStatus($"已添加 {ok} 个下载任务");
        else
            SetStatus($"已添加 {ok} 个，{fail} 个失败：{lastError}", ok == 0);
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var rows = List.SelectedItems.OfType<CloudRow>().ToList();
        if (rows.Count == 0) return;
        string preview = string.Join("\n", rows.Take(4).Select(r => "· " + r.Name));
        if (rows.Count > 4) preview += $"\n… 等共 {rows.Count} 项";
        var answer = MessageBox.Show(this,
            $"确定删除选中的 {rows.Count} 项吗？\n\n{preview}\n\n删除后会移入网盘回收站，可在对应网盘里找回。",
            "删除网盘文件", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;
        string command = Resolver.Command();
        string cookie = Cookie();
        SetBusy(true);
        SetStatus("正在删除…");
        bool ok = false;
        string error = "";
        try
        {
            (ok, error) = await Resolver.CloudDeleteAsync(
                command, _service, rows.Select(r => r.Id).ToList(), cookie, CancellationToken.None);
        }
        finally
        {
            SetBusy(false);
        }
        if (!ok)
        {
            SetStatus("删除失败：" + error, true);
            return;
        }
        SetStatus($"已删除 {rows.Count} 项（移入回收站）");
        await LoadAsync();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
