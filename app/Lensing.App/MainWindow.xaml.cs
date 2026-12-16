using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Lensing.App;

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly Forms.NotifyIcon _tray;
    private readonly DispatcherTimer _tick;
    private readonly DispatcherTimer _clipboardTick;
    private readonly ICollectionView _view;
    private string _lastClipboard = "";
    private string _filter = "all";
    private bool _closingForReal;
    private bool _shutdown;
    private ScrollSmoother? _taskSmoother;
    private ScrollBarFeel? _taskFeel;
    private int _taskMotionTries;
    private const double ApiChipIdleWidth = 24;
    private double _apiExpandedWidth = 86;
    private bool _apiHover;
    private bool _apiForceExpanded;

    public ICollectionView TasksView => _view;

    public MainWindow()
    {
        InitializeComponent();

        _view = CollectionViewSource.GetDefaultView(App.Manager.Tasks);
        _view.Filter = FilterTask;
        DataContext = this;

        App.Manager.Changed += OnManagerChanged;
        App.Manager.TaskCompleted += OnTaskCompleted;
        App.Api.StatusChanged += OnApiStatusChanged;

        _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _tick.Tick += (_, _) => UpdateStatus();
        _tick.Start();

        _clipboardTick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        _clipboardTick.Tick += (_, _) => CheckClipboard();
        _clipboardTick.Start();

        _tray = CreateTray();
        RestoreWindowBounds();
        RefreshView();
        UpdateStatus();
        UpdateApiChip();

        Closing += OnClosing;
        Closed += OnClosed;
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewMouseDown += OnPreviewMouseDown;
        TaskList.PreviewMouseDown += OnTaskListPreviewMouseDown;
        Loaded += (_, _) => SetupTaskListMotion();
        // 任务行是虚拟化模板：窗口加载后才生成/回收重用的行不会经过整树翻译，
        // 容器生成后单独翻一次（绑定文本会被跳过）。
        TaskList.ItemContainerGenerator.StatusChanged += (_, _) =>
        {
            if (TaskList.ItemContainerGenerator.Status == System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated)
                UiLocalizer.TranslateContainers(TaskList);
        };
        SourceInitialized += (_, _) =>
        {
            var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            source?.AddHook(ShowWindowHook);
        };
    }

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // WPF keeps keyboard focus on a TextBox when the click lands on a
        // non-focusable surface (background, row, panel). Leaving the search
        // box ring lit after clicking elsewhere looks like a stuck state.
        if (SearchBox.IsKeyboardFocusWithin && !SearchCard.IsMouseOver)
            Keyboard.ClearFocus();
    }

    private void SetupTaskListMotion()
    {
        var viewer = FindDescendant<ScrollViewer>(TaskList);
        if (viewer == null)
        {
            if (++_taskMotionTries <= 6)
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(SetupTaskListMotion));
            return;
        }
        _taskSmoother ??= new ScrollSmoother(viewer, 56);
        _taskFeel ??= new ScrollBarFeel(viewer);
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

    private IntPtr ShowWindowHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if ((uint)msg == NativeHost.ShowWindowMessage)
        {
            Dispatcher.BeginInvoke(new Action(ShowFromTray));
            handled = true;
        }
        else if ((uint)msg is 0x00A1 or 0x00A3 or 0x00A4) // non-client clicks: border/title
        {
            if (SearchBox.IsKeyboardFocusWithin)
                Dispatcher.BeginInvoke(new Action(Keyboard.ClearFocus));
        }
        return IntPtr.Zero;
    }

    private Forms.NotifyIcon CreateTray()
    {
        var tray = new Forms.NotifyIcon
        {
            Icon = LoadAppIcon(),
            Text = Loc.T("Lensing 下载管理器"),
            Visible = true
        };
        // 托盘右键用和任务列表同一套 WPF 菜单（WPF-UI 的 Fluent 圆角、同一字体字号），
        // 不用 WinForms 方角 ContextMenuStrip。
        tray.MouseUp += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Right)
                ShowTrayMenu();
        };
        tray.DoubleClick += (_, _) => Dispatcher.BeginInvoke(new Action(ShowFromTray));
        return tray;
    }

    private Window? _trayMenuHost;
    private ContextMenu? _trayMenu;

    // 托盘菜单要有一个可见的本进程窗口在前台、并且当弹层的拥有者，否则点别处
    // 菜单不会收起、菜单项也会点不动（主窗口这时可能已经隐藏到托盘了）。所以用一个
    // 1x1 全透明小窗口当宿主：弹出菜单时显示并激活它，菜单收起后再隐藏。
    private Window EnsureTrayMenuHost()
    {
        if (_trayMenuHost != null) return _trayMenuHost;
        _trayMenuHost = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.Manual,
            MinWidth = 0,
            MinHeight = 0,
            Width = 2,
            Height = 2,
            Title = "LensingTrayMenuHost",
            Focusable = false
        };
        return _trayMenuHost;
    }

    private void ShowTrayMenu()
    {
        if (_trayMenu is { IsOpen: true }) _trayMenu.IsOpen = false;
        NativeHost.DismissTrayFlyout();
        var host = EnsureTrayMenuHost();
        var cursor = Forms.Cursor.Position;
        var dpi = VisualTreeHelper.GetDpi(this);
        host.Left = cursor.X / dpi.DpiScaleX;
        host.Top = cursor.Y / dpi.DpiScaleY;
        if (!host.IsVisible) host.Show();
        host.Activate();
        var hostHwnd = new WindowInteropHelper(host).Handle;
        NativeHost.ClaimForeground(hostHwnd);

        var menu = CreateMenu();
        menu.Items.Add(Item("打开 Lensing", ShowFromTray));
        menu.Items.Add(Item("新建下载…", OpenAddDialog));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("全部暂停", () => App.Manager.PauseAll()));
        menu.Items.Add(Item("全部开始", () => App.Manager.ResumeAll()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("退出", ExitApp));
        menu.Placement = PlacementMode.MousePoint;
        menu.PlacementTarget = host;
        menu.Closed += (_, _) =>
        {
            NativeHost.EndMenuForeground(hostHwnd);
            _trayMenu = null;
            host.Hide();
        };
        _trayMenu = menu;
        menu.IsOpen = true;
        _ = CloseTrayTooltipWhileOpenAsync(menu);
    }

    // 资源管理器的托盘图标提示有时在菜单弹出后才出现并盖在菜单上，菜单开着时
    // 盯着关几次；菜单收起就停。
    private static async Task CloseTrayTooltipWhileOpenAsync(ContextMenu menu)
    {
        for (int i = 0; i < 8 && menu.IsOpen; i++)
        {
            await Task.Delay(200);
            if (menu.IsOpen) NativeHost.CloseTrayTooltip();
        }
    }

    private static Drawing.Icon LoadAppIcon()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                var icon = Drawing.Icon.ExtractAssociatedIcon(exe);
                if (icon != null) return icon;
            }
        }
        catch
        {
            // fall back to the stock icon
        }
        return Drawing.SystemIcons.Application;
    }

    private void ShowFromTray()
    {
        ShowInTaskbar = true;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Focus();
    }

    private void ExitApp()
    {
        _closingForReal = true;
        Close();
    }

    private bool _refreshQueued;

    // 批量添加/全部暂停会连续触发很多次变更，合并成一次列表刷新。
    private void OnManagerChanged()
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _refreshQueued = false;
            if (_shutdown) return;
            RefreshView();
            UpdateStatus();
        }));
    }

    private void OnTaskCompleted(TaskItem task)
    {
        if (!App.Config.NotifyDone) return;
        try
        {
            _tray.ShowBalloonTip(3000, Loc.T("下载完成"), task.Name, Forms.ToolTipIcon.Info);
        }
        catch
        {
            // tray notifications are best-effort
        }
    }

    private void OnApiStatusChanged()
    {
        Dispatcher.BeginInvoke(new Action(UpdateApiChip));
    }

    private void UpdateApiChip()
    {
        if (App.Api == null) return;
        if (ApiChip == null) return;

        if (App.Api.Running)
        {
            _apiForceExpanded = false;
            ApiChip.Visibility = Visibility.Visible;
            ApiChip.ToolTip = null;
            ApiDot.Fill = TaskItem.BrushOf("#0F7B0F");
            ApiText.Text = "API :" + App.Api.Port;
            ApiText.Foreground = TaskItem.BrushOf("#0F7B0F");
            MeasureApiText();
            if (_apiHover) ExpandChip(false);
            else CollapseChip(false);
        }
        else if (!App.Config.ApiEnabled)
        {
            _apiHover = false;
            _apiForceExpanded = false;
            ApiChip.Visibility = Visibility.Collapsed;
            ApiChip.BeginAnimation(WidthProperty, null);
            ApiChip.Width = ApiChipIdleWidth;
            ApiText.BeginAnimation(OpacityProperty, null);
            ApiText.Opacity = 0;
        }
        else
        {
            _apiForceExpanded = true;
            ApiChip.Visibility = Visibility.Visible;
            ApiDot.Fill = TaskItem.BrushOf("#C42B1C");
            ApiText.Text = Loc.T("API 启动失败");
            ApiText.Foreground = TaskItem.BrushOf("#C42B1C");
            MeasureApiText();
            ExpandChip(false);
            ApiChip.ToolTip = (string.IsNullOrEmpty(App.Api.LastError)
                ? Loc.T("端口可能被占用") : App.Api.LastError) +
                Loc.T("\n在设置里换一个端口或关闭 API");
        }
    }

    private void MeasureApiText()
    {
        ApiText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double textWidth = ApiText.DesiredSize.Width;
        if (textWidth <= 1) textWidth = 64;
        // border 2 + padding 10 + dot 8 + margin 6 + text + slack 2
        _apiExpandedWidth = 28 + textWidth;
    }

    private void ExpandChip(bool animate)
    {
        ApiChip.Background = Brushes.White;
        ApiChip.BorderBrush = TaskItem.BrushOf("#E5E5E5");
        double from = double.IsNaN(ApiChip.Width) ? ApiChip.ActualWidth : ApiChip.Width;
        if (animate)
        {
            var anim = new DoubleAnimation(from, _apiExpandedWidth, TimeSpan.FromMilliseconds(460))
            {
                EasingFunction = new ElasticEase
                {
                    EasingMode = EasingMode.EaseOut,
                    Oscillations = 1,
                    Springiness = 7
                }
            };
            ApiChip.BeginAnimation(WidthProperty, anim);
            ApiText.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
                {
                    BeginTime = TimeSpan.FromMilliseconds(80)
                });
        }
        else
        {
            ApiChip.BeginAnimation(WidthProperty, null);
            ApiChip.Width = _apiExpandedWidth;
            ApiText.BeginAnimation(OpacityProperty, null);
            ApiText.Opacity = 1;
        }
    }

    private void CollapseChip(bool animate)
    {
        if (_apiForceExpanded) return;
        if (animate && ApiChip.Visibility == Visibility.Visible)
        {
            var anim = new DoubleAnimation(ApiChip.ActualWidth, ApiChipIdleWidth, TimeSpan.FromMilliseconds(200))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
            };
            anim.Completed += (_, _) =>
            {
                if (!_apiHover && !_apiForceExpanded)
                {
                    ApiChip.Background = Brushes.Transparent;
                    ApiChip.BorderBrush = Brushes.Transparent;
                }
            };
            ApiChip.BeginAnimation(WidthProperty, anim);
            ApiText.BeginAnimation(OpacityProperty,
                new DoubleAnimation(ApiText.Opacity, 0, TimeSpan.FromMilliseconds(120)));
        }
        else
        {
            ApiChip.BeginAnimation(WidthProperty, null);
            ApiChip.Width = ApiChipIdleWidth;
            ApiText.BeginAnimation(OpacityProperty, null);
            ApiText.Opacity = 0;
            ApiChip.Background = Brushes.Transparent;
            ApiChip.BorderBrush = Brushes.Transparent;
        }
    }

    private void ApiChip_MouseEnter(object sender, MouseEventArgs e)
    {
        _apiHover = true;
        if (App.Api?.Running == true) ExpandChip(true);
    }

    private void ApiChip_MouseLeave(object sender, MouseEventArgs e)
    {
        _apiHover = false;
        if (App.Api?.Running == true) CollapseChip(true);
    }

    private bool FilterTask(object item)
    {
        if (item is not TaskItem task) return false;
        string q = SearchBox?.Text?.Trim() ?? "";
        if (q.Length > 0 &&
            task.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 &&
            task.Url.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
            return false;
        return _filter switch
        {
            "active" => task.State is TaskState.Running or TaskState.Queued or TaskState.Paused,
            "done" => task.State == TaskState.Done,
            _ => true
        };
    }

    private void RefreshView()
    {
        if (_view == null) return;
        _view.Refresh();
        bool anyTasks = App.Manager.Tasks.Count > 0;
        bool anyView = _view.Cast<object>().Any();
        if (EmptyPanel != null)
        {
            EmptyPanel.Visibility = anyView ? Visibility.Collapsed : Visibility.Visible;
            EmptyTitle.Text = Loc.T(anyTasks ? "没有匹配的任务" : "还没有下载任务");
            EmptyHint.Text = Loc.T(anyTasks ? "换个关键词或筛选条件试试" : "把链接粘贴到 Lensing，或让浏览器扩展自动接管下载");
            EmptyAction.Visibility = anyTasks ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void UpdateStatus()
    {
        if (StatusText == null) return;
        int total = App.Manager.Tasks.Count;
        int active = App.Manager.ActiveCount;
        double speed = App.Manager.TotalSpeed;
        StatusText.Text = Loc.F("{0} 个任务 · {1} 个活动 · {2}",
            total, active, speed > 1 ? Fmt.Speed(speed) : "0 B/s");
        if (PauseAllButton != null)
            PauseAllButton.IsEnabled = App.Manager.Tasks.Any(t => t.State is TaskState.Running or TaskState.Queued);
        if (ResumeAllButton != null)
            ResumeAllButton.IsEnabled = App.Manager.Tasks.Any(t =>
                t.State is TaskState.Paused or TaskState.Error or TaskState.Cancelled);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateSearchHint();
        RefreshView();
    }

    private void SearchBox_FocusChanged(object sender, KeyboardFocusChangedEventArgs e) => UpdateSearchHint();

    private void UpdateSearchHint()
    {
        if (SearchHint == null) return;
        SearchHint.Visibility = string.IsNullOrEmpty(SearchBox.Text) && !SearchBox.IsKeyboardFocused
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void Filter_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string tag && rb.IsChecked == true)
        {
            _filter = tag;
            RefreshView();
        }
    }

    private void Add_Click(object sender, RoutedEventArgs e) => OpenAddDialog();

    private void OpenAddDialog()
    {
        var dialog = new AddWindow { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            foreach (var request in dialog.ToRequests())
                App.Manager.Add(request);
        }
    }

    private CloudFilesWindow? _cloudWindow;

    private void Netdisk_Click(object sender, RoutedEventArgs e)
    {
        // 非模态单实例：主界面在网盘窗口开着时仍可操作；再点「网盘文件」只把已开的窗口提到前面。
        if (_cloudWindow != null)
        {
            if (_cloudWindow.WindowState == WindowState.Minimized)
                _cloudWindow.WindowState = WindowState.Normal;
            _cloudWindow.Activate();
            return;
        }
        var dialog = new CloudFilesWindow { Owner = this };
        dialog.Closed += (_, _) => _cloudWindow = null;
        _cloudWindow = dialog;
        dialog.Show();
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(App.Config.Clone()) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            string oldLang = App.Config.Lang;
            // 「跟随系统」在当前系统就是 English 时改选 English 不需要重启：比较实际生效的语言。
            bool langChanged = !string.Equals(Loc.Effective(dialog.Settings.Lang), Loc.Effective(oldLang),
                StringComparison.OrdinalIgnoreCase);
            App.ApplySettings(dialog.Settings);
            AutoStart.Sync(dialog.Settings.AutoStart);
            App.Manager.Nudge();
            UpdateApiChip();
            if (langChanged)
            {
                var prompt = new MessageDialog(
                    "界面语言已更改，重启 Lensing 后生效。是否立即重启？",
                    "立即重启", "稍后", "") { Owner = this };
                if (prompt.ShowDialog() == true) App.Restart();
            }
        }
    }

    private void PauseAll_Click(object sender, RoutedEventArgs e) => App.Manager.PauseAll();

    private void ResumeAll_Click(object sender, RoutedEventArgs e) => App.Manager.ResumeAll();

    private static TaskItem? TaskOf(object sender) => (sender as FrameworkElement)?.DataContext as TaskItem;

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null)
        {
            if (d is T match) return match;
            d = d is Visual || d is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    private void Pause_Click(object sender, RoutedEventArgs e)
    {
        var task = TaskOf(sender);
        if (task != null) App.Manager.Pause(task);
    }

    private void Resume_Click(object sender, RoutedEventArgs e)
    {
        var task = TaskOf(sender);
        if (task != null) App.Manager.Resume(task);
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        var task = TaskOf(sender);
        if (task != null) OpenTask(task);
    }

    private void OpenTask(TaskItem task)
    {
        try
        {
            if (!string.IsNullOrEmpty(task.OutputPath) && File.Exists(task.OutputPath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe",
                    "/select,\"" + task.OutputPath + "\"") { UseShellExecute = true });
                return;
            }
            string dir = !string.IsNullOrEmpty(task.OutputPath)
                ? Path.GetDirectoryName(task.OutputPath) ?? task.Dir
                : task.Dir;
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            App.Log("open task: " + ex.Message);
        }
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        var task = TaskOf(sender);
        if (task == null) return;
        ShowTaskMenu(task, sender as FrameworkElement);
    }

    private void OnTaskListPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton is not (MouseButton.Middle or MouseButton.Right)) return;
        var item = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (item?.DataContext is not TaskItem task) return;

        e.Handled = true;
        if (e.ChangedButton == MouseButton.Middle)
        {
            App.Manager.Remove(task, false);
            return;
        }
        TaskList.SelectedItem = task;
        ShowTaskMenu(task, null);
    }

    private void ShowTaskMenu(TaskItem task, FrameworkElement? target)
    {
        var menu = CreateMenu();
        if (!string.IsNullOrEmpty(task.OutputPath) && File.Exists(task.OutputPath))
        {
            menu.Items.Add(Item("打开文件", () =>
            {
                try { Process.Start(new ProcessStartInfo(task.OutputPath) { UseShellExecute = true }); } catch { }
            }));
            menu.Items.Add(Item("打开所在文件夹", () => OpenTask(task)));
        }
        else
        {
            menu.Items.Add(Item("打开下载目录", () => OpenTask(task)));
        }

        menu.Items.Add(Item("复制下载地址", () =>
        {
            try { Clipboard.SetText(task.Url); } catch { }
        }));
        if (!string.IsNullOrEmpty(task.Sha256))
            menu.Items.Add(Item("复制 SHA-256", () =>
            {
                try { Clipboard.SetText(task.Sha256); } catch { }
            }));

        menu.Items.Add(new Separator());
        if (task.State is TaskState.Paused or TaskState.Error or TaskState.Cancelled)
            menu.Items.Add(Item("重试 / 继续", () => App.Manager.Resume(task)));
        if (task.State is TaskState.Running or TaskState.Queued)
            menu.Items.Add(Item("暂停", () => App.Manager.Pause(task)));
        if (task.State is not (TaskState.Done or TaskState.Cancelled or TaskState.Error))
            menu.Items.Add(Item("取消", () => App.Manager.Cancel(task)));
        menu.Items.Add(Item("移除任务", () => App.Manager.Remove(task, false)));
        if (!string.IsNullOrEmpty(task.OutputPath) && File.Exists(task.OutputPath))
            menu.Items.Add(Item("移除并删除文件", () => App.Manager.Remove(task, true)));

        if (target != null)
            menu.PlacementTarget = target;
        else
            menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private static ContextMenu CreateMenu() => new()
    {
        // The "..." trigger uses the Fluent icon font; without an explicit
        // family the popup inherits it and Chinese labels turn into boxes.
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"),
        FontSize = 12,
        Foreground = TaskItem.BrushOf("#2B2B2B")
    };

    private static MenuItem Item(string header, Action action)
    {
        var item = new MenuItem { Header = Loc.T(header) };
        item.Click += (_, _) => action();
        return item;
    }

    private void CheckClipboard()
    {
        if (_shutdown || !App.Config.ClipboardWatch) return;
        try
        {
            if (!Clipboard.ContainsText()) return;
            string text = Clipboard.GetText().Trim();
            if (text.Length == 0 || text == _lastClipboard) return;
            _lastClipboard = text;
            if (text.Length > 8192 || text.Contains('\n') || text.Contains('\r')) return;
            if (!DownloadEngine.IsHttp(text)) return;
            if (App.Manager.Tasks.Any(t =>
                    (t.State is TaskState.Running or TaskState.Queued or TaskState.Paused) &&
                    string.Equals(t.Url, text, StringComparison.OrdinalIgnoreCase)))
                return;
            var task = App.Manager.Add(new TaskRequest { Url = text });
            _tray.ShowBalloonTip(2500, Loc.T("已添加到 Lensing"), task.Name, Forms.ToolTipIcon.Info);
        }
        catch
        {
            // clipboard can be locked by other processes
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.N && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            OpenAddDialog();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && TaskList.SelectedItem is TaskItem task)
        {
            // 在搜索框里按 Delete 是删文字，不能把选中的任务删掉。
            if (SearchBox.IsKeyboardFocusWithin ||
                Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase)
                return;
            App.Manager.Remove(task, false);
            e.Handled = true;
        }
    }

    private void RestoreWindowBounds()
    {
        var cfg = App.Config;
        if (cfg.WinW < MinWidth || cfg.WinH < MinHeight) return;
        double left = SystemParameters.VirtualScreenLeft;
        double top = SystemParameters.VirtualScreenTop;
        double width = SystemParameters.VirtualScreenWidth;
        double height = SystemParameters.VirtualScreenHeight;
        if (cfg.WinX < left - 40 || cfg.WinX > left + width - 120 ||
            cfg.WinY < top - 40 || cfg.WinY > top + height - 120) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = Math.Max(left, Math.Min(cfg.WinX, left + width - 200));
        Top = Math.Max(top, Math.Min(cfg.WinY, top + height - 160));
        Width = Math.Min(cfg.WinW, Math.Max(MinWidth, width - 60));
        Height = Math.Min(cfg.WinH, Math.Max(MinHeight, height - 60));
    }

    private void SaveWindowBounds()
    {
        var cfg = App.Config;
        Rect bounds = WindowState == WindowState.Maximized
            ? RestoreBounds
            : new Rect(Left, Top, Width, Height);
        if (bounds.Width >= MinWidth && bounds.Height >= MinHeight)
        {
            cfg.WinX = bounds.X;
            cfg.WinY = bounds.Y;
            cfg.WinW = bounds.Width;
            cfg.WinH = bounds.Height;
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        SaveWindowBounds();
        if (!_closingForReal && App.Config.CloseToTray)
        {
            e.Cancel = true;
            Hide();
            // 这里原本会弹「已隐藏到托盘」的气泡通知，但 Win11 会把它画成右下角的
            // 系统 toast，正好压住托盘右键菜单并吞掉那一块的点击，所以不再弹。
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        ShutdownEngine();
    }

    public void ShutdownEngine()
    {
        if (_shutdown) return;
        _shutdown = true;
        try { _tick.Stop(); } catch { }
        try { _clipboardTick.Stop(); } catch { }
        try { App.Api?.Stop(); } catch { }
        try { App.Manager?.Shutdown(); } catch { }
        try
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        catch { }
        try
        {
            if (_trayMenu != null) _trayMenu.IsOpen = false;
            _trayMenuHost?.Close();
            _trayMenuHost = null;
        }
        catch { }
        try { App.Config.Save(); } catch { }
    }
}
