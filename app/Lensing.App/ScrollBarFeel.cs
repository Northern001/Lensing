using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace Lensing.App;

/// <summary>
/// Gives the vertical scrollbar an elastic thumb: it stretches along the track
/// while the content is moving and springs back (with a small squash on stop).
/// Only a RenderTransform is animated, so layout and hit-testing stay intact.
/// </summary>
internal sealed class ScrollBarFeel
{
    private readonly ScrollViewer _viewer;
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly DispatcherTimer _timer;
    private ScrollBar? _bar;
    private double _stretch = 1;
    private double _velocity;
    private double _energy;
    private long _lastTicks = Stopwatch.GetTimestamp();
    private bool Attached => _bar != null;

    public ScrollBarFeel(ScrollViewer viewer)
    {
        _viewer = viewer;
        _timer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _timer.Tick += OnTick;
        viewer.ScrollChanged += OnScrollChanged;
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
        _bar = bar;
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!Attached) Attach();
        if (!Attached || Math.Abs(e.VerticalChange) < 0.01) return;

        long now = Stopwatch.GetTimestamp();
        double dt = (now - _lastTicks) / (double)Stopwatch.Frequency;
        _lastTicks = now;
        if (dt < 0.002) dt = 0.016;
        if (dt > 0.25) dt = 0.05; // resumed after idle: don't over-count

        double speed = Math.Abs(e.VerticalChange) / dt;          // px per second
        _energy = Math.Min(1.0, Math.Max(_energy * 0.8, speed / 700.0));
        if (!_timer.IsEnabled) _timer.Start();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        const double step = 0.016;
        _energy *= 0.86;
        double target = 1 + 0.42 * _energy;

        // Damped spring: fast attack, slight overshoot on release.
        _velocity += (target - _stretch) * 900.0 * step - _velocity * 26.0 * step;
        _stretch += _velocity * step;
        if (_stretch < 0.88) { _stretch = 0.88; _velocity = 0; }
        if (_stretch > 1.5) { _stretch = 1.5; _velocity = 0; }

        _scale.ScaleY = _stretch;
        _scale.ScaleX = Math.Clamp(1 - (_stretch - 1) * 0.4, 0.88, 1.06);

        if (_energy < 0.004 && Math.Abs(_stretch - 1) < 0.002 && Math.Abs(_velocity) < 0.01)
        {
            _stretch = 1;
            _velocity = 0;
            _scale.ScaleY = 1;
            _scale.ScaleX = 1;
            _timer.Stop();
        }
    }
}
