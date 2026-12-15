using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Lensing.App;

public sealed class CloudRow
{
    public bool IsDir { get; set; }
    public bool IsDeleted { get; set; }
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
    private bool _inTrash;
    private bool _canRestore;
    private bool _canDelete;
    private string _capsService = "";

    public CloudFilesWindow()
    {
        InitializeComponent();
        TitleBarControl.Title = Loc.T("网盘文件");
        List.ItemsSource = _rows;
        PopulateServices();
        _stack.Push(("", "根目录"));
        ApplyMode();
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
        UpButton.IsEnabled = !busy && !_inTrash && _stack.Count > 1;
        RefreshButton.IsEnabled = !busy;
        TrashToggle.IsEnabled = !busy;
        UpdateSelectionButtons();
    }

    private void UpdateSelectionButtons()
    {
        if (!_ready) return;
        var rows = List.SelectedItems.OfType<CloudRow>().ToList();
        if (_inTrash)
        {
            RestoreButton.IsEnabled = !_busy && _canRestore && rows.Count > 0;
            PurgeButton.IsEnabled = !_busy && _canDelete && rows.Count > 0;
            EmptyTrashButton.IsEnabled = !_busy && _canDelete && _rows.Count > 0;
            DeleteButton.IsEnabled = false;
            DownloadButton.IsEnabled = false;
            return;
        }
        DeleteButton.IsEnabled = !_busy && rows.Count > 0;
        DownloadButton.IsEnabled = !_busy && rows.Any(r => !r.IsDir);
    }

    /// <summary>按文件/回收站模式切换路径图标、表头、空状态与底部按钮。</summary>
    private void ApplyMode()
    {
        PathIcon.Text = _inTrash ? "\uE74D" : "\uE8B7";
        TimeHeader.Text = Loc.T(_inTrash ? "删除时间" : "修改时间");
        EmptyIcon.Text = _inTrash ? "\uE74D" : "\uE8B7";
        EmptyLabel.Text = Loc.T(_inTrash ? "回收站是空的" : "此文件夹为空");
        RestoreButton.Visibility = _inTrash && _canRestore ? Visibility.Visible : Visibility.Collapsed;
        PurgeButton.Visibility = _inTrash && _canDelete ? Visibility.Visible : Visibility.Collapsed;
        EmptyTrashButton.Visibility = _inTrash && _canDelete ? Visibility.Visible : Visibility.Collapsed;
        DeleteButton.Visibility = _inTrash ? Visibility.Collapsed : Visibility.Visible;
        DownloadButton.Visibility = _inTrash ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task LoadAsync()
    {
        if (!_ready || _busy) return;
        ApplyMode();
        if (_inTrash)
        {
            PathText.Text = Loc.T("回收站");
        }
        else
        {
            PathText.Text = string.Join(" / ", _stack.Reverse().Select(x => x.Name));
        }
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
            if (_inTrash)
            {
                if (_capsService != _service)
                {
                    _canRestore = false;
                    _canDelete = false;
                    var caps = await Resolver.CloudTrashCapsAsync(command, _service, cookie, CancellationToken.None);
                    if (!caps.Ok)
                    {
                        _rows.Clear();
                        EmptyPanel.Visibility = Visibility.Collapsed;
                        SetStatus("读取回收站失败：" + caps.Error, true);
                        return;
                    }
                    _canRestore = caps.CanRestore;
                    _canDelete = caps.CanDelete;
                    _capsService = _service;
                    ApplyMode();
                }
                var (ok, error, entries) = await Resolver.CloudTrashListAsync(
                    command, _service, cookie, CancellationToken.None);
                if (!ok)
                {
                    _rows.Clear();
                    EmptyPanel.Visibility = Visibility.Collapsed;
                    SetStatus("读取回收站失败：" + error, true);
                    return;
                }
                _rows.Clear();
                foreach (var e in entries
                             .OrderByDescending(x => x.Modified, StringComparer.Ordinal)
                             .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    _rows.Add(new CloudRow
                    {
                        IsDir = e.IsDir,
                        IsDeleted = true,
                        Id = e.Id,
                        Name = e.Name,
                        Size = e.Size,
                        ModifiedText = FormatTime(e.Modified)
                    });
                }
                EmptyPanel.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                string tail = _canDelete ? "" : " · 彻底删除请在" + ServiceName(_service) + "官方网页或 App 里操作";
                SetStatus($"回收站 · 共 {_rows.Count} 项" + tail);
            }
            else
            {
                var current = _stack.Peek();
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
        }
        catch (Exception ex)
        {
            _rows.Clear();
            EmptyPanel.Visibility = Visibility.Collapsed;
            SetStatus((_inTrash ? "读取回收站失败：" : "读取失败：") + ex.Message, true);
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
            if (!_inTrash)
            {
                _stack.Clear();
                _stack.Push(("", "根目录"));
            }
            await LoadAsync();
        }
    }

    private async void TrashToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        bool want = TrashToggle.IsChecked == true;
        if (_busy)
        {
            TrashToggle.IsChecked = _inTrash;
            return;
        }
        if (want == _inTrash) return;
        _inTrash = want;
        List.SelectedItems.Clear();
        await LoadAsync();
    }

    private async void Up_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _inTrash || _stack.Count <= 1) return;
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
        if (_busy || _inTrash) return;
        if (List.SelectedItem is CloudRow row && row.IsDir)
        {
            _stack.Push((row.Id, row.Name));
            await LoadAsync();
        }
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelectionButtons();

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _inTrash) return;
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
        if (_busy || _inTrash) return;
        var rows = List.SelectedItems.OfType<CloudRow>().ToList();
        if (rows.Count == 0) return;
        var dialog = new ConfirmDialog(
            "删除网盘文件",
            Loc.F("删除选中的 {0} 项？", rows.Count),
            rows.Select(r => r.Name),
            "删除后会移入网盘回收站，可在对应网盘里找回。",
            "删除") { Owner = this };
        if (dialog.ShowDialog() != true) return;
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

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !_inTrash) return;
        var rows = List.SelectedItems.OfType<CloudRow>().ToList();
        if (rows.Count == 0) return;
        if (!_canRestore)
        {
            SetStatus("当前网盘不支持在 Lensing 里恢复回收站文件", true);
            return;
        }
        string command = Resolver.Command();
        string cookie = Cookie();
        SetBusy(true);
        SetStatus("正在恢复…");
        bool ok = false;
        string error = "";
        try
        {
            (ok, error) = await Resolver.CloudTrashRestoreAsync(
                command, _service, rows.Select(r => r.Id).ToList(), cookie, CancellationToken.None);
        }
        finally
        {
            SetBusy(false);
        }
        if (!ok)
        {
            SetStatus("恢复失败：" + error, true);
            return;
        }
        SetStatus($"已恢复 {rows.Count} 项");
        await LoadAsync();
    }

    private async void Purge_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !_inTrash) return;
        var rows = List.SelectedItems.OfType<CloudRow>().ToList();
        if (rows.Count == 0) return;
        if (!_canDelete)
        {
            SetStatus("这个网盘的彻底删除需要官方安全验证，请到网页版或 App 的回收站里操作", true);
            return;
        }
        var dialog = new ConfirmDialog(
            "彻底删除文件",
            Loc.F("彻底删除选中的 {0} 项？", rows.Count),
            rows.Select(r => r.Name),
            "彻底删除后无法恢复，文件将从网盘永久移除。",
            "彻底删除") { Owner = this };
        if (dialog.ShowDialog() != true) return;
        string command = Resolver.Command();
        string cookie = Cookie();
        SetBusy(true);
        SetStatus("正在彻底删除…");
        bool ok = false;
        string error = "";
        try
        {
            (ok, error) = await Resolver.CloudTrashDeleteAsync(
                command, _service, rows.Select(r => r.Id).ToList(), cookie, CancellationToken.None);
        }
        finally
        {
            SetBusy(false);
        }
        if (!ok)
        {
            SetStatus("彻底删除失败：" + error, true);
            return;
        }
        SetStatus($"已彻底删除 {rows.Count} 项");
        await LoadAsync();
    }

    private async void EmptyTrash_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !_inTrash || _rows.Count == 0) return;
        if (!_canDelete)
        {
            SetStatus("这个网盘清空回收站需要官方安全验证，请到网页版或 App 的回收站里操作", true);
            return;
        }
        var dialog = new ConfirmDialog(
            "清空回收站",
            Loc.F("清空回收站里的 {0} 项？", _rows.Count),
            _rows.Select(r => r.Name),
            "清空后文件将被彻底删除，无法恢复。",
            "清空回收站") { Owner = this };
        if (dialog.ShowDialog() != true) return;
        string command = Resolver.Command();
        string cookie = Cookie();
        SetBusy(true);
        SetStatus("正在清空回收站…");
        bool ok = false;
        string error = "";
        try
        {
            (ok, error) = await Resolver.CloudTrashEmptyAsync(command, _service, cookie, CancellationToken.None);
        }
        finally
        {
            SetBusy(false);
        }
        if (!ok)
        {
            SetStatus("清空回收站失败：" + error, true);
            return;
        }
        SetStatus("回收站已清空");
        await LoadAsync();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
