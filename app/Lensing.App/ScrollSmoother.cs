using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Lensing.App;

/// <summary>
/// Smooth wheel scrolling and track paging for a ScrollViewer.
/// Animation is driven by <see cref="CompositionTarget.Rendering"/> (one step
/// per composed frame, vsync-aligned) instead of a 15ms DispatcherTimer, so it
/// no longer beats against the display refresh and looks like native WinUI.
/// </summary>
internal sealed class ScrollSmoother
{
    private static readonly bool ScrollDebug =
        Environment.GetEnvironmentVariable("LENSING_SCROLL_DEBUG") == "1";

    private readonly ScrollViewer _viewer;
    private readonly double _step;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<double> _frames = new();
    private double _target;
    private long _lastStamp;
    private long _lastInput;
    private TimeSpan _lastRender = TimeSpan.MinValue;
    private bool _running;

    /// <summary>true = bottom edge, false = top edge.</summary>
    public event Action<bool>? EdgeHit;

    public ScrollSmoother(ScrollViewer viewer, double step = 52)
    {
        _viewer = viewer;
        _step = step;
        viewer.PreviewMouseWheel += OnWheel;
        viewer.PreviewMouseLeftButtonDown += OnMouseDown;
        viewer.Unloaded += (_, _) => Stop();
    }

    public void ScrollTo(double offset)
    {
        _target = Math.Clamp(offset, 0, _viewer.ScrollableHeight);
        _lastInput = _clock.ElapsedTicks;
        Start();
    }

    private void Start()
    {
        if (_running) return;
        _lastStamp = _clock.ElapsedTicks;
        _lastRender = TimeSpan.MinValue;
        _running = true;
        if (ScrollDebug) _frames.Clear();
        CompositionTarget.Rendering += OnFrame;
    }

    private void Stop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnFrame;
        if (ScrollDebug && _frames.Count > 3)
        {
            double sum = 0, max = 0;
            int slow = 0;
            foreach (var ms in _frames)
            {
                sum += ms;
                if (ms > max) max = ms;
                if (ms > 20) slow++;
            }
            App.Log(string.Format(
                "scroll frames={0} avg={1:F1}ms max={2:F1}ms slow20={3}",
                _frames.Count, sum / _frames.Count, max, slow));
        }
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || _viewer.ScrollableHeight <= 0) return;
        var inner = FindAncestor<ScrollViewer>(e.OriginalSource as DependencyObject);
        if (inner != null && inner != _viewer && inner.ScrollableHeight > 0) return;
        e.Handled = true;
        Wheel(e.Delta);
    }

    /// <summary>Glide the viewer by one or more wheel notches (120 = one notch).</summary>
    public void Wheel(int delta)
    {
        if (_viewer.ScrollableHeight <= 0) return;
        if (!_running) _target = _viewer.VerticalOffset;
        double raw = _target - delta / 120.0 * _step;
        double max = _viewer.ScrollableHeight;
        if (raw >= max) EdgeHit?.Invoke(true);
        else if (raw <= 0) EdgeHit?.Invoke(false);
        _target = Math.Clamp(raw, 0, max);
        _lastInput = _clock.ElapsedTicks;
        Start();
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_running)
        {
            Stop();
            _target = _viewer.VerticalOffset;
        }
        if (e.Handled || e.OriginalSource is not DependencyObject source) return;
        var bar = FindAncestor<ScrollBar>(source);
        if (bar == null || FindAncestor<ScrollViewer>(bar) != _viewer) return;
        if (bar.Template.FindName("PART_Track", bar) is not Track track) return;
        var thumb = track.Thumb;
        if (thumb == null || thumb.ActualHeight <= 0) return;
        var p = e.GetPosition(bar);
        double top = thumb.TranslatePoint(new Point(0, 0), bar).Y;
        if (p.Y >= top && p.Y <= top + thumb.ActualHeight) return;
        e.Handled = true;
        if (!_running) _target = _viewer.VerticalOffset;
        double page = Math.Max(80, _viewer.ViewportHeight * 0.8);
        double max = _viewer.ScrollableHeight;
        double raw = _target + (p.Y < top ? -page : page);
        if (raw >= max) EdgeHit?.Invoke(true);
        else if (raw <= 0) EdgeHit?.Invoke(false);
        _target = Math.Clamp(raw, 0, max);
        _lastInput = _clock.ElapsedTicks;
        Start();
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        // WPF can raise Rendering more than once for the same composed frame
        // (our ScrollToVerticalOffset invalidates layout again). Advance at
        // most once per RenderingTime, otherwise the easing degenerates into
        // a tight loop of thousands of sub-millisecond steps.
        if (e is RenderingEventArgs render)
        {
            if (render.RenderingTime == _lastRender) return;
            _lastRender = render.RenderingTime;
        }

        long now = _clock.ElapsedTicks;
        double idle = (now - _lastInput) / (double)Stopwatch.Frequency;
        double goal = Math.Clamp(_target, 0, _viewer.ScrollableHeight);
        double current = _viewer.VerticalOffset;
        double diff = goal - current;
        // Pixel virtualization may quantize the reported offset, so a 0.4px
        // threshold can never be reached and the render loop would spin.
        // 1px is invisible; also force-settle shortly after the last input.
        if (Math.Abs(diff) < 1.0 || idle > 1.2)
        {
            _viewer.ScrollToVerticalOffset(goal);
            Stop();
            return;
        }

        // Time-based easing: same feel regardless of frame jitter. ~75ms
        // time constant, so a wheel notch glides for roughly 260ms, closer
        // to the WinUI scroll animation instead of feeling snappy.
        double dt = (now - _lastStamp) / (double)Stopwatch.Frequency;
        _lastStamp = now;
        if (dt <= 0 || dt > 0.5) dt = 0.016;
        if (ScrollDebug) _frames.Add(dt * 1000.0);
        double factor = Math.Clamp(1 - Math.Exp(-dt / 0.075), 0.04, 0.9);
        _viewer.ScrollToVerticalOffset(current + diff * factor);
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
}
