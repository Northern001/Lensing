using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Lensing.App;

/// <summary>
/// Windows 11「设置」风格的细滚动条行为：静止时是一根仍然看得清的淡灰细条，
/// 悬停或滚动（滚轮/拖动）时恢复全亮并加粗，滚动结束后稍等片刻淡回静止状态。
/// 滑到顶/底就是直接停住，滑块不做任何压缩、拉伸或回弹。
/// </summary>
internal sealed class ScrollBarFeel
{
    private readonly ScrollViewer _viewer;
    private ScrollBar? _bar;
    private Thumb? _thumb;
    private readonly DispatcherTimer _fade;
    private bool _pointerOver;

    private bool Attached => _thumb != null;
    // Windows 11「设置」的细滚动条在静止时仍清楚可见（只是一根淡灰细线）；
    // 0.3 会把 #9A9A9A 几乎淡成白底，滚完一轮后滑块像是消失了。
    private const double IdleOpacity = 0.62;

    public ScrollBarFeel(ScrollViewer viewer)
    {
        _viewer = viewer;
        viewer.ScrollChanged += OnScrollChanged;
        viewer.PreviewMouseWheel += OnWheel;
        viewer.Loaded += (_, _) => Attach();
        viewer.Unloaded += (_, _) => _fade.Stop();
        _fade = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(1400)
        };
        _fade.Tick += (_, _) =>
        {
            _fade.Stop();
            if (!_pointerOver) FadeTo(IdleOpacity, 360);
        };
        if (viewer.IsLoaded) Attach();
    }

    private void Attach()
    {
        if (Attached) return;
        _viewer.ApplyTemplate();
        if (_viewer.Template.FindName("PART_VerticalScrollBar", _viewer) is not ScrollBar bar) return;
        bar.ApplyTemplate();
        if (bar.Template.FindName("PART_Track", bar) is not Track track) return;
        var thumb = track.Thumb;
        if (thumb == null) return;
        _thumb = thumb;
        _bar = bar;
        // Windows 11 style: the overlay bar stays faintly visible while idle
        // and comes back to full strength on hover or while the content is moving.
        bar.Opacity = IdleOpacity;
        bar.MouseEnter += (_, _) =>
        {
            _pointerOver = true;
            _fade.Stop();
            FadeTo(1, 120);
        };
        bar.MouseLeave += (_, _) =>
        {
            _pointerOver = false;
            ScheduleFade();
        };
    }

    private void Reveal()
    {
        if (_bar == null || !_bar.IsEnabled) return;
        _fade.Stop();
        if (_bar.Opacity < 0.98) FadeTo(1, 120);
        if (!_pointerOver) _fade.Start();
    }

    private void ScheduleFade()
    {
        _fade.Stop();
        _fade.Start();
    }

    private void FadeTo(double opacity, double milliseconds)
    {
        if (_bar == null) return;
        var animation = new DoubleAnimation(opacity, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.HoldEnd
        };
        _bar.BeginAnimation(UIElement.OpacityProperty, animation,
            HandoffBehavior.SnapshotAndReplace);
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (_viewer.ScrollableHeight <= 0) return;
        Reveal();
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!Attached) Attach();
        if (!Attached) return;
        if (Math.Abs(e.VerticalChange) > 0.01) Reveal();
    }
}
