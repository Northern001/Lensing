using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Lensing.App;

/// <summary>
/// Boundary squash for the vertical scrollbar: the thumb keeps its normal
/// length while scrolling, but when the content hits the top or bottom edge
/// (wheel or dragging) it briefly compresses into that edge and springs back.
/// Only a RenderTransform is animated, so layout and hit-testing stay intact.
/// </summary>
internal sealed class ScrollBarFeel
{
    private readonly ScrollViewer _viewer;
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly DispatcherTimer _timer;
    private ScrollBar? _bar;
    private Thumb? _thumb;
    private double _squash;
    private double _scaleY = 1;
    private double _velocity;
    private bool _bottom;

    private bool Attached => _thumb != null;

    public ScrollBarFeel(ScrollViewer viewer)
    {
        _viewer = viewer;
        _timer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _timer.Tick += OnTick;
        viewer.ScrollChanged += OnScrollChanged;
        // ScrollSmoother marks wheel events handled; listen anyway so the
        // boundary squash also triggers when the list is already at the edge.
        viewer.AddHandler(UIElement.PreviewMouseWheelEvent,
            new MouseWheelEventHandler(OnWheel), true);
        viewer.Loaded += (_, _) => Attach();
        viewer.Unloaded += (_, _) => _timer.Stop();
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
        thumb.RenderTransformOrigin = new Point(0.5, 0.5);
        thumb.RenderTransform = _scale;
        _thumb = thumb;
        _bar = bar;
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (_viewer.ScrollableHeight <= 0) return;
        bool down = e.Delta < 0;
        if (down && _viewer.VerticalOffset >= _viewer.ScrollableHeight - 0.5)
            Bump(true);
        else if (!down && _viewer.VerticalOffset <= 0.5)
            Bump(false);
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!Attached) Attach();
        if (!Attached) return;
        if (e.VerticalChange > 0.5 &&
            _viewer.VerticalOffset >= _viewer.ScrollableHeight - 0.5)
            Bump(true);
        else if (e.VerticalChange < -0.5 && _viewer.VerticalOffset <= 0.5)
            Bump(false);
    }

    /// <summary>Squash the thumb into the top or bottom edge, then release.</summary>
    private void Bump(bool bottom)
    {
        if (!Attached || _thumb == null) return;
        _bottom = bottom;
        _squash = 1;
        // Compress towards the edge we just hit instead of around the middle.
        _thumb.RenderTransformOrigin = new Point(0.5, bottom ? 1 : 0);
        if (!_timer.IsEnabled) _timer.Start();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        const double step = 0.016;
        _squash *= 0.90;
        double target = 1 - 0.20 * _squash;

        _velocity += (target - _scaleY) * 700.0 * step - _velocity * 22.0 * step;
        _scaleY += _velocity * step;
        if (_scaleY < 0.72) { _scaleY = 0.72; _velocity = 0; }
        if (_scaleY > 1.04) { _scaleY = 1.04; _velocity = 0; }

        _scale.ScaleY = _scaleY;
        _scale.ScaleX = 1 + (1 - _scaleY) * 0.5;

        if (_squash < 0.003 && Math.Abs(_scaleY - 1) < 0.002 && Math.Abs(_velocity) < 0.01)
        {
            _squash = 0;
            _scaleY = 1;
            _velocity = 0;
            _scale.ScaleY = 1;
            _scale.ScaleX = 1;
            if (_thumb != null) _thumb.RenderTransformOrigin = new Point(0.5, 0.5);
            _timer.Stop();
        }
    }
}
