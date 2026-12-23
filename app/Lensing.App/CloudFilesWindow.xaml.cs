using System.Collections.ObjectModel;
using System.Diagnostics;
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
    // 目录/回收站列表的短时缓存：上一级、来回切换服务时秒开；刷新按钮绕过缓存。
    private readonly Dictionary<string, (DateTime At, List<CloudEntry> Entries)> _cache = new(StringComparer.Ordinal);
    private static readonly string[] SupportedServices = { "aliyun", "115", "baidu", "xunlei", "139", "tianyi" };
    private const double DirCacheSeconds = 20;
    private const double TrashCacheSeconds = 8;
    private string _service = "aliyun";
    private bool _ready;
    private bool _busy;
    private bool _loading;
    private bool _rebuilding;
    private bool _inTrash;
    private bool _canRestore = true;
    private bool _canDelete = true;
    private CancellationTokenSource? _loadCts;
    private ScrollSmoother? _listSmoother;
    private ScrollBarFeel? _listFeel;
    private ScrollSmoother? _svcSmoother;
    private ScrollBarFeel? _svcFeel;
    private int _listMotionTries;

    public CloudFilesWindow()
    {
        InitializeComponent();
        TitleBarControl.Title = Loc.T("网盘文件");
        // 窗口不在任务栏单独占位：缩下去就找不到还原入口，这里直接阻止最小化。
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
        };
        List.ItemsSource = _rows;
        PopulateServices();
        UpdateCaps();
        _stack.Push(("", "根目录"));
        ApplyMode();
        SetLoading(false);
        List.Loaded += (_, _) => SetupListMotion();
        // 服务下拉的列表也挂上平滑滚动与细滚动条，和窗口内其它列表一致。
        ServiceBox.ApplyTemplate();
        if (ServiceBox.Template?.FindName("ServiceListScroll", ServiceBox) is ScrollViewer svcScroll)
        {
            _svcSmoother = new ScrollSmoother(svcScroll, 44);
            _svcFeel = new ScrollBarFeel(svcScroll);
        }
        Loaded += async (_, _) => { _ready = true; await LoadAsync(); };
    }

    private void SetupListMotion()
    {
        var viewer = FindDescendant<ScrollViewer>(List);
        if (viewer == null)
        {
            if (++_listMotionTries <= 6)
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(SetupListMotion));
            return;
        }
        _listSmoother ??= new ScrollSmoother(viewer, 48);
        _listFeel ??= new ScrollBarFeel(viewer);
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var nested = FindDescendant<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }

    private static string ServiceName(string key) =>
        Loc.T(PanServices.All.FirstOrDefault(s => s.Key == key)?.Name ?? key);

    /// <summary>回收站能力：六家都能恢复与彻底删除；百度彻底删除接口会要求完成官方安全验证（见 HandleBaiduVerify）。</summary>
    private void UpdateCaps()
    {
        _canRestore = true;
        _canDelete = true;
    }

    private const string BaiduWebUrl = "https://pan.baidu.com/disk/main";

    /// <summary>回收站底部状态栏里对「彻底删除」的补充说明。</summary>
    private string TrashHint()
    {
        if (string.Equals(_service, "baidu", StringComparison.OrdinalIgnoreCase))
            return " · 彻底删除需在百度完成安全验证";
        return _canDelete ? "" : " · 彻底删除请在" + ServiceName(_service) + "官方网页或 App 里操作";
    }

    /// <summary>百度回收站彻底删除/清空被百度安全验证拦下时：说明原因并可直接打开百度网盘网页版。</summary>
    private bool HandleBaiduVerify(string error, IReadOnlyCollection<string> names)
    {
        if (!string.Equals(_service, "baidu", StringComparison.OrdinalIgnoreCase) ||
            !error.Contains("安全验证", StringComparison.Ordinal))
            return false;
        var dialog = new ConfirmDialog(
            "需要百度安全验证",
            "百度网盘彻底删除前需要安全验证",
            names,
            "这是百度网盘的限制，Lensing 无法代为验证；可以打开百度网盘网页版回收站手动彻底删除。",
            "打开百度网盘回收站") { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            try { Process.Start(new ProcessStartInfo(BaiduWebUrl) { UseShellExecute = true }); } catch { }
            SetStatus("已打开百度网盘网页版：请在回收站里手动彻底删除");
        }
        else
        {
            SetStatus("百度网盘彻底删除需要完成百度安全验证", true);
        }
        return true;
    }

    private void PopulateServices(string? selectKey = null)
    {
        _rebuilding = true;
        ServiceBox.Items.Clear();
        ComboBoxItem? firstLogged = null;
        ComboBoxItem? wanted = null;
        foreach (var key in SupportedServices)
        {
            // 下拉只列已经登录（有凭据）的网盘：登录一个显示一个，没登录的不占位置。
            if (!App.Config.NetdiskCookies.TryGetValue(key, out var saved) || string.IsNullOrWhiteSpace(saved))
                continue;
            var item = new ComboBoxItem { Content = ServiceName(key), Tag = key };
            ServiceBox.Items.Add(item);
            if (firstLogged == null) firstLogged = item;
            if (string.Equals(key, selectKey, StringComparison.OrdinalIgnoreCase)) wanted = item;
        }
        var pick = wanted ?? firstLogged;
        _service = pick != null ? (string)pick.Tag! : "";
        ServiceBox.SelectedItem = pick;
        _rebuilding = false;
    }

    private async void Accounts_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var dialog = new NetdiskAccountsWindow(App.Config.NetdiskCookies) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        App.Config.NetdiskCookies = new Dictionary<string, string>(dialog.Cookies, StringComparer.OrdinalIgnoreCase);
        try { App.Config.Save(); } catch (Exception ex) { App.Log("accounts save: " + ex.Message); }
        _stack.Clear();
        _stack.Push(("", "根目录"));
        _cache.Clear();
        PopulateServices(_service);
        UpdateCaps();
        await LoadAsync();
    }

    private string Cookie() =>
        App.Config.NetdiskCookies.TryGetValue(_service, out var c) ? c : "";

    private void SetStatus(string text, bool error = false)
    {
        StatusText.Text = Loc.T(text);
        StatusText.Foreground = new SolidColorBrush(error
            ? Color.FromRgb(0xD1, 0x34, 0x38)
            : Color.FromRgb(0x6B, 0x6B, 0x6B));
    }

    /// <summary>危险/写操作进行中：禁用整个窗口的控件。</summary>
    private void SetBusy(bool busy)
    {
        _busy = busy;
        ServiceBox.IsEnabled = !busy && ServiceBox.Items.Count > 0;
        TrashToggle.IsEnabled = !busy && _service.Length > 0;
        RefreshButton.IsEnabled = !busy && _service.Length > 0;
        UpButton.IsEnabled = !busy && !_inTrash && _service.Length > 0 && _stack.Count > 1;
        UpdateSelectionButtons();
    }

    /// <summary>读取列表进行中：显示转圈提示；仍允许用户点击别处打断这次读取。</summary>
    private void SetLoading(bool loading)
    {
        _loading = loading;
        LoadingPanel.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        if (loading) EmptyPanel.Visibility = Visibility.Collapsed;
        // 进入/离开子目录只走 SetLoading，不经过 SetBusy；导航控件的可用状态必须在这里同步。
        ServiceBox.IsEnabled = !_busy && ServiceBox.Items.Count > 0;
        TrashToggle.IsEnabled = !_busy && _service.Length > 0;
        RefreshButton.IsEnabled = !_busy && _service.Length > 0;
        UpButton.IsEnabled = !_busy && !_inTrash && _service.Length > 0 && _stack.Count > 1;
        UpdateSelectionButtons();
    }

    private void UpdateSelectionButtons()
    {
        if (!_ready) return;
        var rows = List.SelectedItems.OfType<CloudRow>().ToList();
        bool idle = !_busy && !_loading && _service.Length > 0;
        if (_inTrash)
        {
            RestoreButton.IsEnabled = idle && _canRestore && rows.Count > 0;
            PurgeButton.IsEnabled = idle && _canDelete && rows.Count > 0;
            EmptyTrashButton.IsEnabled = idle && _canDelete && _rows.Count > 0;
            DeleteButton.IsEnabled = false;
            DownloadButton.IsEnabled = false;
            return;
        }
        DeleteButton.IsEnabled = idle && rows.Count > 0;
        DownloadButton.IsEnabled = idle && rows.Any(r => !r.IsDir);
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

    private void ApplyEntries(List<CloudEntry> entries, bool deleted)
    {
        _rows.Clear();
        IEnumerable<CloudEntry> ordered = deleted
            ? entries.OrderByDescending(x => x.Modified, StringComparer.Ordinal)
                     .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            : entries.OrderByDescending(x => x.IsDir)
                     .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase);
        foreach (var e in ordered)
        {
            _rows.Add(new CloudRow
            {
                IsDir = e.IsDir,
                IsDeleted = deleted,
                Id = e.Id,
                Name = e.Name,
                Size = e.Size,
                ModifiedText = FormatTime(e.Modified)
            });
        }
        EmptyPanel.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetListStatus()
    {
        if (_inTrash)
        {
            SetStatus($"回收站 · 共 {_rows.Count} 项" + TrashHint());
        }
        else
        {
            SetStatus($"共 {_rows.Count} 项" + (_stack.Peek().Id.Length > 0 ? " · 双击文件夹进入" : ""));
        }
    }

    private async Task LoadAsync(bool force = false)
    {
        if (!_ready) return;
        _loadCts?.Cancel();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        ApplyMode();
        string parentId = _inTrash ? "" : _stack.Peek().Id;
        PathText.Text = _inTrash ? Loc.T("回收站") : string.Join(" / ", _stack.Reverse().Select(x => x.Name));
        if (_service.Length == 0)
        {
            _rows.Clear();
            EmptyPanel.Visibility = Visibility.Collapsed;
            _loadCts = null;
            SetLoading(false);
            cts.Dispose();
            SetStatus("还没有登录任何网盘：请点右上角「管理网盘登录」登录。", true);
            return;
        }
        string cookie = Cookie();
        if (cookie.Length == 0)
        {
            _rows.Clear();
            EmptyPanel.Visibility = Visibility.Collapsed;
            _loadCts = null;
            SetLoading(false);
            cts.Dispose();
            SetStatus("还没有登录" + ServiceName(_service) + "：请点右上角「管理网盘登录」登录。", true);
            return;
        }
        string command = Resolver.Command();
        if (command.Length == 0)
        {
            _rows.Clear();
            EmptyPanel.Visibility = Visibility.Collapsed;
            _loadCts = null;
            SetLoading(false);
            cts.Dispose();
            SetStatus("还没有配置网盘解析器。", true);
            return;
        }
        string cacheKey = (_inTrash ? "T:" : "D:") + _service + "\n" + parentId;
        double ttl = _inTrash ? TrashCacheSeconds : DirCacheSeconds;
        if (!force && _cache.TryGetValue(cacheKey, out var hit) &&
            (DateTime.UtcNow - hit.At).TotalSeconds < ttl)
        {
            _loadCts = null;
            cts.Dispose();
            ApplyEntries(hit.Entries, _inTrash);
            SetLoading(false);
            SetListStatus();
            return;
        }
        _rows.Clear();
        EmptyPanel.Visibility = Visibility.Collapsed;
        SetLoading(true);
        SetStatus("正在读取…");
        try
        {
            bool ok;
            string error;
            List<CloudEntry> entries;
            if (_inTrash)
                (ok, error, entries) = await Resolver.CloudTrashListAsync(command, _service, cookie, cts.Token);
            else
                (ok, error, entries) = await Resolver.CloudListAsync(command, _service, parentId, cookie, cts.Token);
            if (!ReferenceEquals(_loadCts, cts) || cts.IsCancellationRequested) return;
            if (!ok)
            {
                _rows.Clear();
                EmptyPanel.Visibility = Visibility.Collapsed;
                SetStatus((_inTrash ? "读取回收站失败：" : "读取失败：") + error, true);
                return;
            }
            _cache[cacheKey] = (DateTime.UtcNow, entries);
            ApplyEntries(entries, _inTrash);
            SetListStatus();
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_loadCts, cts) || cts.IsCancellationRequested) return;
            _rows.Clear();
            EmptyPanel.Visibility = Visibility.Collapsed;
            SetStatus((_inTrash ? "读取回收站失败：" : "读取失败：") + ex.Message, true);
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                _loadCts = null;
                SetLoading(false);
            }
            cts.Dispose();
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
        if (!_ready || _rebuilding || _busy) return;
        if (ServiceBox.SelectedItem is ComboBoxItem item && item.Tag is string service)
        {
            if (service == _service) return;
            _service = service;
            UpdateCaps();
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
        await LoadAsync(force: true);
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelectionButtons();

    /// <summary>双击文件夹进入：直接按鼠标下的那一行判断，不依赖 SelectedItem 是否已更新。</summary>
    private async Task OpenFolderAsync(CloudRow row)
    {
        if (_busy || _inTrash || !row.IsDir) return;
        _stack.Push((row.Id, row.Name));
        await LoadAsync();
    }

    /// <summary>鼠标左键双击行内任意位置进入文件夹；鼠标中键点行：文件视图移入回收站，回收站视图确认后彻底删除。</summary>
    private void List_PreviewMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_busy || _loading) return;
        var clicked = FindListRow(e.OriginalSource as DependencyObject)?.DataContext as CloudRow;
        if (clicked == null) return;
        if (e.ChangedButton == System.Windows.Input.MouseButton.Left && e.ClickCount == 2)
        {
            if (clicked.IsDir && !_inTrash)
            {
                e.Handled = true;
                _ = OpenFolderAsync(clicked);
            }
            return;
        }
        if (e.ChangedButton == System.Windows.Input.MouseButton.Middle)
        {
            e.Handled = true;
            _ = MiddleDeleteAsync(clicked);
        }
    }

    /// <summary>右键点某一行时先选中它（多选状态下右键已选中的行则保留多选）。</summary>
    private void List_PreviewMouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var container = FindListRow(e.OriginalSource as DependencyObject);
        if (container?.DataContext is not CloudRow) return;
        if (!container.IsSelected)
        {
            List.SelectedItems.Clear();
            container.IsSelected = true;
        }
    }

    private void List_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        MenuOpen.Header = Loc.T("打开");
        MenuDownload.Header = Loc.T("下载所选");
        MenuDelete.Header = Loc.T("删除所选");
        MenuRestore.Header = Loc.T("恢复所选");
        MenuPurge.Header = Loc.T("彻底删除");
        MenuEmpty.Header = Loc.T("清空回收站");
        MenuRefresh.Header = Loc.T("刷新");
        var rows = List.SelectedItems.OfType<CloudRow>().ToList();
        bool idle = !_busy && !_loading;
        if (_inTrash)
        {
            MenuOpen.Visibility = Visibility.Collapsed;
            MenuDownload.Visibility = Visibility.Collapsed;
            MenuDelete.Visibility = Visibility.Collapsed;
            MenuRestore.Visibility = _canRestore ? Visibility.Visible : Visibility.Collapsed;
            MenuRestore.IsEnabled = idle && _canRestore && rows.Count > 0;
            MenuPurge.Visibility = _canDelete ? Visibility.Visible : Visibility.Collapsed;
            MenuPurge.IsEnabled = idle && _canDelete && rows.Count > 0;
            MenuEmpty.Visibility = _canDelete ? Visibility.Visible : Visibility.Collapsed;
            MenuEmpty.IsEnabled = idle && _canDelete && _rows.Count > 0;
        }
        else
        {
            MenuOpen.Visibility = Visibility.Visible;
            MenuOpen.IsEnabled = idle && rows.Any(r => r.IsDir);
            MenuDownload.Visibility = Visibility.Visible;
            MenuDownload.IsEnabled = idle && rows.Any(r => !r.IsDir);
            MenuDelete.Visibility = Visibility.Visible;
            MenuDelete.IsEnabled = idle && rows.Count > 0;
            MenuRestore.Visibility = Visibility.Collapsed;
            MenuPurge.Visibility = Visibility.Collapsed;
            MenuEmpty.Visibility = Visibility.Collapsed;
        }
        MenuRefresh.IsEnabled = !_busy;
    }

    private async void MenuOpen_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _inTrash) return;
        var dir = List.SelectedItems.OfType<CloudRow>().FirstOrDefault(r => r.IsDir);
        if (dir != null) await OpenFolderAsync(dir);
    }

    /// <summary>列表键盘操作：Enter 打开选中的文件夹，Backspace 返回上一级。</summary>
    private async void List_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (_busy || _inTrash) return;
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            if (List.SelectedItem is CloudRow row && row.IsDir)
            {
                e.Handled = true;
                await OpenFolderAsync(row);
            }
        }
        else if (e.Key == System.Windows.Input.Key.Back && _stack.Count > 1)
        {
            e.Handled = true;
            _stack.Pop();
            await LoadAsync();
        }
    }

    private static ListViewItem? FindListRow(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is ListViewItem item) return item;
            if (source is Visual || source is System.Windows.Media.Media3D.Visual3D)
                source = VisualTreeHelper.GetParent(source);
            else
                source = LogicalTreeHelper.GetParent(source);
        }
        return null;
    }

    private async Task MiddleDeleteAsync(CloudRow row)
    {
        if (_busy || _loading) return;
        if (_inTrash)
        {
            if (!_canDelete)
            {
                SetStatus("这个网盘的彻底删除需要官方安全验证，请到网页版或 App 的回收站里操作", true);
                return;
            }
            var dialog = new ConfirmDialog(
                "彻底删除文件",
                Loc.F("彻底删除选中的 {0} 项？", 1),
                new[] { row.Name },
                "彻底删除后无法恢复，文件将从网盘永久移除。",
                "彻底删除") { Owner = this };
            if (dialog.ShowDialog() != true) return;
            await RunTrashPurgeAsync(new List<CloudRow> { row });
            return;
        }
        string cookie = Cookie();
        if (cookie.Length == 0) return;
        string command = Resolver.Command();
        SetBusy(true);
        SetStatus("正在删除…");
        bool ok = false;
        string error = "";
        try
        {
            (ok, error) = await Resolver.CloudDeleteAsync(
                command, _service, new[] { row.Id }, cookie, CancellationToken.None);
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
        RemoveRowsAfterSuccess(new List<CloudRow> { row }, "已移入回收站");
    }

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
                    var svc = PanServices.All.FirstOrDefault(p => p.Key == _service);
                    string serviceHome = svc != null && svc.Hosts.Length > 0
                        ? "https://" + svc.Hosts[0] + "/" : "";
                    App.Manager.Add(new TaskRequest
                    {
                        Url = file.Url,
                        Dir = App.Config.Dir,
                        Name = name,
                        Threads = App.Config.Threads,
                        UserAgent = file.UserAgent,
                        Referer = file.Referer,
                        Cookie = file.Cookie,
                        AudioUrl = file.AudioUrl,
                        ExplicitName = true,
                        Start = true,
                        // 直链 403 过期时由 DownloadManager 用 Pending 里的 service + 文件 ID 调 CloudDirectAsync 重取直链。
                        // cloud_direct 直接读取用户自己云盘里的文件，不产生临时转存副本，Cleanup 保持解析器返回值（通常为空）。
                        ResolveUrl = serviceHome,
                        ResolveCookie = cookie,
                        Pending = PanServices.CloudFilePending(_service, row.Id),
                        Cleanup = file.Cleanup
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

    /// <summary>操作成功后直接从列表里移除对应行（不等第二次网络读取），状态栏给出结果。</summary>
    private void RemoveRowsAfterSuccess(IReadOnlyCollection<CloudRow> removed, string note)
    {
        int n = 0;
        foreach (var row in removed)
        {
            if (_rows.Remove(row)) n++;
        }
        _cache.Clear();
        EmptyPanel.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_inTrash)
        {
            SetStatus($"回收站 · 共 {_rows.Count} 项 · {note} {n} 项" + TrashHint());
        }
        else
        {
            SetStatus($"共 {_rows.Count} 项 · {note} {n} 项" + (_stack.Peek().Id.Length > 0 ? " · 双击文件夹进入" : ""));
        }
        UpdateSelectionButtons();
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
        RemoveRowsAfterSuccess(rows, "已移入回收站");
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
        RemoveRowsAfterSuccess(rows, "已恢复");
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
        await RunTrashPurgeAsync(rows);
    }

    private async Task RunTrashPurgeAsync(List<CloudRow> rows)
    {
        if (_busy || rows.Count == 0) return;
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
            if (!HandleBaiduVerify(error, rows.Select(r => r.Name).ToList()))
                SetStatus("彻底删除失败：" + error, true);
            return;
        }
        RemoveRowsAfterSuccess(rows, "已彻底删除");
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
            if (!HandleBaiduVerify(error, _rows.Select(r => r.Name).ToList()))
                SetStatus("清空回收站失败：" + error, true);
            return;
        }
        _rows.Clear();
        _cache.Clear();
        EmptyPanel.Visibility = Visibility.Visible;
        SetStatus("回收站已清空");
        UpdateSelectionButtons();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
