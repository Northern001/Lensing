using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Lensing.App;

/// <summary>
/// Smooth wheel scrolling and track paging for a ScrollViewer.
/// </summary>
internal sealed class ScrollSmoother
{
    private readonly ScrollViewer _viewer;
    private readonly DispatcherTimer _timer;
    private readonly double _step;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _target;
    private long _lastStamp;

    /// <summary>true = bottom edge, false = top edge.</summary>
    public event Action<bool>? EdgeHit;

    public ScrollSmoother(ScrollViewer viewer, double step = 52)
    {
        _viewer = viewer;
        _step = step;
        _timer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(15)
        };
        _timer.Tick += OnTick;
        viewer.PreviewMouseWheel += OnWheel;
        viewer.PreviewMouseLeftButtonDown += OnMouseDown;
        viewer.Unloaded += (_, _) => _timer.Stop();
    }

    public void ScrollTo(double offset)
    {
        _target = Math.Clamp(offset, 0, _viewer.ScrollableHeight);
        _lastStamp = _clock.ElapsedTicks;
        _timer.Start();
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || _viewer.ScrollableHeight <= 0) return;
        var inner = FindAncestor<ScrollViewer>(e.OriginalSource as DependencyObject);
        if (inner != null && inner != _viewer && inner.ScrollableHeight > 0) return;
        e.Handled = true;
        if (!_timer.IsEnabled) _target = _viewer.VerticalOffset;
        double raw = _target - e.Delta / 120.0 * _step;
        double max = _viewer.ScrollableHeight;
        if (raw >= max) EdgeHit?.Invoke(true);
        else if (raw <= 0) EdgeHit?.Invoke(false);
        _target = Math.Clamp(raw, 0, max);
        if (!_timer.IsEnabled) _lastStamp = _clock.ElapsedTicks;
        _timer.Start();
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_timer.IsEnabled)
        {
            _timer.Stop();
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
        if (!_timer.IsEnabled) _target = _viewer.VerticalOffset;
        double page = Math.Max(80, _viewer.ViewportHeight * 0.8);
        double max = _viewer.ScrollableHeight;
        double raw = _target + (p.Y < top ? -page : page);
        if (raw >= max) EdgeHit?.Invoke(true);
        else if (raw <= 0) EdgeHit?.Invoke(false);
        _target = Math.Clamp(raw, 0, max);
        _timer.Start();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        double goal = Math.Clamp(_target, 0, _viewer.ScrollableHeight);
        double current = _viewer.VerticalOffset;
        double diff = goal - current;
        if (Math.Abs(diff) < 0.4)
        {
            _viewer.ScrollToVerticalOffset(goal);
            _timer.Stop();
            return;
        }

        // Time-based easing: same feel regardless of timer jitter. ~60ms
        // time constant, so a wheel notch glides for roughly 200ms.
        long now = _clock.ElapsedTicks;
        double dt = (now - _lastStamp) / (double)Stopwatch.Frequency;
        _lastStamp = now;
        if (dt <= 0 || dt > 0.5) dt = 0.016;
        double factor = Math.Clamp(1 - Math.Exp(-dt / 0.06), 0.05, 0.9);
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
