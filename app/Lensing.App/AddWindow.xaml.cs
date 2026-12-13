using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Lensing.App;

public partial class AddWindow : Window
{
    private List<TaskRequest> _requests = new();
    private double _advHeight;
    private int _advAnimGen;
    private System.Windows.Media.RectangleGeometry? _advClipGeometry;
    private ScrollViewer? _scrollAnimTarget;
    private double _scrollTarget;
    private DispatcherTimer? _scrollTimer;

    public AddWindow()
    {
        InitializeComponent();
        DirBox.Text = App.Config.Dir;
        ThreadsBox.Text = Math.Clamp(App.Config.Threads, 1, 32).ToString();
        Loaded += (_, _) =>
        {
            UrlBox.Focus();
            Dispatcher.BeginInvoke(new Action(WarmAdvanced),
                System.Windows.Threading.DispatcherPriority.Background);
        };
        Closed += (_, _) => _scrollTimer?.Stop();
    }

    private void AdvToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (AdvToggle.IsChecked == true) ExpandAdvanced();
        else CollapseAdvanced();
    }

    private void WarmAdvanced()
    {
        if (AdvToggle.IsChecked == true || !IsLoaded) return;
        EnsureAdvHeight();
        AdvClip.Height = 0;
        AdvClip.Clip = null;
        AdvPanel.Visibility = Visibility.Collapsed;
        UpdateLayout();
    }

    private void EnsureAdvHeight()
    {
        if (_advHeight > 0) return;
        AdvPanel.Visibility = Visibility.Visible;
        AdvClip.BeginAnimation(HeightProperty, null);
        AdvClip.Height = double.NaN;
        UpdateLayout();
        _advHeight = AdvClip.ActualHeight;
        AdvClip.Height = 0;
        AdvClip.Clip = null;
        _advClipGeometry = null;
        UpdateLayout();
    }

    private void ExpandAdvanced()
    {
        EnsureAdvHeight();
        int gen = ++_advAnimGen;
        AdvPanel.Visibility = Visibility.Visible;
        AdvClip.BeginAnimation(HeightProperty, null);
        AdvClip.Height = _advHeight;
        AdvClip.UpdateLayout();
        double width = Math.Max(1, AdvClip.ActualWidth);
        double from = _advClipGeometry?.Rect.Height ?? 0;
        var geometry = new System.Windows.Media.RectangleGeometry(new Rect(0, 0, width, from));
        AdvClip.Clip = geometry;
        _advClipGeometry = geometry;
        AdvPanel.CacheMode = new System.Windows.Media.BitmapCache();
        AdvSlide.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, null);
        AdvSlide.Y = 0;
        var slide = new DoubleAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromMilliseconds(520)
        };
        slide.KeyFrames.Add(new EasingDoubleKeyFrame(-26, KeyTime.FromPercent(0)));
        slide.KeyFrames.Add(new EasingDoubleKeyFrame(9, KeyTime.FromPercent(0.55),
            new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        slide.KeyFrames.Add(new EasingDoubleKeyFrame(-3, KeyTime.FromPercent(0.76),
            new QuadraticEase { EasingMode = EasingMode.EaseInOut }));
        slide.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1),
            new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        AdvSlide.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, slide);
        var animation = new RectAnimation(
            new Rect(0, 0, width, from),
            new Rect(0, 0, width, _advHeight),
            TimeSpan.FromMilliseconds(380))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        };
        animation.Completed += (_, _) =>
        {
            if (gen != _advAnimGen || AdvToggle.IsChecked != true) return;
            AdvClip.Clip = null;
            _advClipGeometry = null;
            AdvPanel.CacheMode = null;
        };
        geometry.BeginAnimation(System.Windows.Media.RectangleGeometry.RectProperty, animation);
    }

    private void CollapseAdvanced()
    {
        int gen = ++_advAnimGen;
        AdvSlide.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, null);
        AdvSlide.Y = 0;
        double newMax = Math.Max(0, Scroll.ScrollableHeight - _advHeight);
        if (Scroll.VerticalOffset > newMax + 1)
        {
            _scrollAnimTarget = Scroll;
            _scrollTarget = newMax;
            StartScroll(Scroll);
        }
        AdvPanel.Visibility = Visibility.Visible;
        AdvClip.BeginAnimation(HeightProperty, null);
        AdvClip.Height = _advHeight;
        AdvClip.UpdateLayout();
        double width = Math.Max(1, AdvClip.ActualWidth);
        double from = _advClipGeometry?.Rect.Height ?? _advHeight;
        var geometry = new System.Windows.Media.RectangleGeometry(new Rect(0, 0, width, from));
        AdvClip.Clip = geometry;
        _advClipGeometry = geometry;
        AdvPanel.CacheMode = new System.Windows.Media.BitmapCache();
        var animation = new RectAnimation(
            new Rect(0, 0, width, from),
            new Rect(0, 0, width, 0),
            TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
        };
        animation.Completed += (_, _) =>
        {
            if (gen != _advAnimGen) return;
            AdvClip.Height = 0;
            AdvPanel.Visibility = Visibility.Collapsed;
            AdvClip.Clip = null;
            _advClipGeometry = null;
            AdvPanel.CacheMode = null;
            AdvClip.BeginAnimation(HeightProperty, null);
        };
        geometry.BeginAnimation(System.Windows.Media.RectangleGeometry.RectProperty, animation);
    }

    private void Scroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || Scroll.ScrollableHeight <= 0) return;
        var inner = FindAncestor<ScrollViewer>(e.OriginalSource as DependencyObject);
        if (inner != null && inner != Scroll && inner.ScrollableHeight > 0) return;
        e.Handled = true;
        if (_scrollTimer == null || !_scrollTimer.IsEnabled || _scrollAnimTarget != Scroll)
            _scrollTarget = Scroll.VerticalOffset;
        _scrollTarget = Math.Clamp(
            _scrollTarget - e.Delta / 120.0 * 52.0, 0, Scroll.ScrollableHeight);
        StartScroll(Scroll);
    }

    private void Scroll_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_scrollTimer != null && _scrollTimer.IsEnabled)
        {
            _scrollTimer.Stop();
            if (_scrollAnimTarget != null) _scrollTarget = _scrollAnimTarget.VerticalOffset;
        }
    }

    private void SlimScrollBar_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ScrollBar bar) return;
        if (bar.Template.FindName("PART_Track", bar) is not Track track) return;
        var thumb = track.Thumb;
        if (thumb == null || thumb.ActualHeight <= 0) return;
        var viewer = FindAncestor<ScrollViewer>(bar);
        if (viewer == null || viewer != Scroll) return;
        var p = e.GetPosition(bar);
        double top = thumb.TranslatePoint(new Point(0, 0), bar).Y;
        if (p.Y >= top && p.Y <= top + thumb.ActualHeight) return;
        e.Handled = true;
        if (_scrollTimer == null || !_scrollTimer.IsEnabled || _scrollAnimTarget != viewer)
            _scrollTarget = viewer.VerticalOffset;
        double page = Math.Max(80, viewer.ViewportHeight * 0.8);
        _scrollTarget = Math.Clamp(
            _scrollTarget + (p.Y < top ? -page : page), 0, viewer.ScrollableHeight);
        StartScroll(viewer);
    }

    private void StartScroll(ScrollViewer viewer)
    {
        _scrollAnimTarget = viewer;
        if (_scrollTimer == null)
        {
            _scrollTimer = new DispatcherTimer(DispatcherPriority.Input)
            {
                Interval = TimeSpan.FromMilliseconds(15)
            };
            _scrollTimer.Tick += (_, _) =>
            {
                var target = _scrollAnimTarget;
                if (target == null)
                {
                    _scrollTimer!.Stop();
                    return;
                }
                double goal = Math.Clamp(_scrollTarget, 0, target.ScrollableHeight);
                double current = target.VerticalOffset;
                double diff = goal - current;
                if (Math.Abs(diff) < 0.4)
                {
                    target.ScrollToVerticalOffset(goal);
                    _scrollTimer!.Stop();
                    return;
                }
                target.ScrollToVerticalOffset(current + diff * 0.32);
            };
        }
        if (!_scrollTimer.IsEnabled) _scrollTimer.Start();
    }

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

    public List<TaskRequest> ToRequests() => _requests;

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.FolderBrowserDialog();
        dialog.Description = "选择保存目录";
        dialog.SelectedPath = DirBox.Text;
        dialog.ShowNewFolderButton = true;
        if (dialog.ShowDialog() == Forms.DialogResult.OK)
            DirBox.Text = dialog.SelectedPath;
    }

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;
        var urls = ParseUrls();
        if (urls.Count == 0)
        {
            ShowError("先粘贴至少一个下载链接。");
            UrlBox.Focus();
            return;
        }
        for (int i = 0; i < urls.Count; i++)
        {
            string url = urls[i];
            if (!DownloadEngine.IsHttp(url))
            {
                ShowError("第 " + (i + 1) + " 个链接不是 http/https（1.1 的托管内核暂不支持 FTP）。");
                return;
            }
            if (url.Length > 8192)
            {
                ShowError("链接过长：第 " + (i + 1) + " 个。");
                return;
            }
        }

        string dir = DirBox.Text.Trim();
        if (dir.Length == 0)
        {
            ShowError("请选择保存目录。");
            return;
        }
        try
        {
            dir = Path.GetFullPath(dir);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        }
        catch (Exception ex)
        {
            ShowError("保存目录不可用：" + ex.Message);
            return;
        }

        if (!int.TryParse(ThreadsBox.Text.Trim(), out int threads) || threads < 1 || threads > 32)
        {
            ShowError("连接数需要在 1 到 32 之间。");
            return;
        }

        string referer = Sanitize(RefererBox.Text);
        string cookie = Sanitize(CookieBox.Text);
        var mirrors = new List<string>();
        foreach (var raw in MirrorBox.Text.Split('\n'))
        {
            string mirror = raw.Trim();
            if (mirror.Length == 0) continue;
            if (!DownloadEngine.IsHttp(mirror))
            {
                ShowError("镜像地址必须是 http/https：" + mirror);
                return;
            }
            if (!mirrors.Contains(mirror)) mirrors.Add(mirror);
        }

        string name = DownloadEngine.CleanFileName(NameBox.Text.Trim());
        _requests = new List<TaskRequest>();
        foreach (var url in urls)
        {
            _requests.Add(new TaskRequest
            {
                Url = url,
                Dir = dir,
                Name = urls.Count == 1 ? name : "",
                Referer = referer,
                Cookie = cookie,
                Threads = threads,
                Mirrors = mirrors,
                Force = ForceCheck.IsChecked == true,
                Start = true
            });
        }
        DialogResult = true;
    }

    private List<string> ParseUrls()
    {
        var list = new List<string>();
        foreach (var raw in UrlBox.Text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (!list.Contains(line)) list.Add(line);
        }
        return list;
    }

    private static string Sanitize(string text) =>
        string.IsNullOrWhiteSpace(text) ? "" : text.Replace("\r", "").Replace("\n", "").Trim();

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
