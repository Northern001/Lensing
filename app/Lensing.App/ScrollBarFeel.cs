using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Lensing.App;

/// <summary>
/// Boundary squash for the vertical scrollbar: the thumb keeps its normal
/// length while scrolling, but when the content hits the top or bottom edge
/// (wheel or dragging) it briefly compresses into that edge and springs back.
/// Only a RenderTransform is animated, so layout and hit-testing stay intact.
/// The spring runs on CompositionTarget.Rendering with a real frame delta.
/// </summary>
internal sealed class ScrollBarFeel
{
    private readonly ScrollViewer _viewer;
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private ScrollBar? _bar;
    private Thumb? _thumb;
    private double _scaleY = 1;
    private double _velocity;
    private long _holdUntil;
    private long _lastStamp;
    private TimeSpan _lastRender = TimeSpan.MinValue;
    private bool _bottom;
    private bool _running;

    private bool Attached => _thumb != null;

    public ScrollBarFeel(ScrollViewer viewer, ScrollSmoother? smoother = null)
    {
        _viewer = viewer;
        if (smoother != null) smoother.EdgeHit += BumpEdge;
        viewer.ScrollChanged += OnScrollChanged;
        // Registered before the ScrollSmoother, so it still sees the wheel
        // unhandled even when the list is already parked at an edge.
        viewer.PreviewMouseWheel += OnWheel;
        viewer.Loaded += (_, _) => Attach();
        viewer.Unloaded += (_, _) => Stop();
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
        if (down && _viewer.VerticalOffset >= _viewer.ScrollableHeight - 2)
            Bump(true);
        else if (!down && _viewer.VerticalOffset <= 2)
            Bump(false);
    }

    private void BumpEdge(bool bottom) => Bump(bottom);

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!Attached) Attach();
        if (!Attached) return;
        // The smoother's last step can be a fraction of a pixel; any
        // movement that ends within a couple of pixels of an edge counts.
        if (e.VerticalChange > 0.01 &&
            _viewer.VerticalOffset >= _viewer.ScrollableHeight - 2)
            Bump(true);
        else if (e.VerticalChange < -0.01 && _viewer.VerticalOffset <= 2)
            Bump(false);
    }

    /// <summary>Squash the thumb into the top or bottom edge, then release.</summary>
    private void Bump(bool bottom)
    {
        if (!Attached || _thumb == null) return;
        _bottom = bottom;
        // Hold a gentle squash briefly, then let one soft spring do the
        // compression and release (iOS-style, no snap).
        _holdUntil = Environment.TickCount64 + 180;
        // Compress towards the edge we just hit instead of around the middle.
        _thumb.RenderTransformOrigin = new Point(0.5, bottom ? 1 : 0);
        Start();
    }

    private void Start()
    {
        if (_running) return;
        _lastStamp = _clock.ElapsedTicks;
        _lastRender = TimeSpan.MinValue;
        _running = true;
        CompositionTarget.Rendering += OnFrame;
    }

    private void Stop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        long now = _clock.ElapsedTicks;
        double dt = (now - _lastStamp) / (double)Stopwatch.Frequency;
        _lastStamp = now;
        if (dt <= 0 || dt > 0.1) dt = 0.016;

        bool holding = Environment.TickCount64 < _holdUntil;
        double target = holding ? 0.88 : 1.0;

        // Damping ratio ~0.75, response ~0.4s: the same soft bounce iOS
        // uses for its volume HUD, instead of a hard snap.
        _velocity += (target - _scaleY) * 400.0 * dt - _velocity * 30.0 * dt;
        _scaleY += _velocity * dt;
        if (_scaleY < 0.84) { _scaleY = 0.84; _velocity = 0; }
        if (_scaleY > 1.03) { _scaleY = 1.03; _velocity = 0; }

        _scale.ScaleY = _scaleY;
        _scale.ScaleX = 1 + (1 - _scaleY) * 0.35;

        if (!holding && Math.Abs(_scaleY - 1) < 0.0015 && Math.Abs(_velocity) < 0.01)
        {
            _scaleY = 1;
            _velocity = 0;
            _scale.ScaleY = 1;
            _scale.ScaleX = 1;
            if (_thumb != null) _thumb.RenderTransformOrigin = new Point(0.5, 0.5);
            Stop();
        }
    }
}
