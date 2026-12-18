using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace Lensing.App;

/// <summary>任务行的状态配色（原先挂在 TaskItem 上的 WPF 属性，核心库不再依赖 WPF）。</summary>
public static class UiBrushes
{
    private static readonly Dictionary<string, Brush> Cache = new();

    public static Brush Of(string hex)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(hex, out var cached)) return cached;
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            Cache[hex] = brush;
            return brush;
        }
    }
}

public sealed class StateBrushConverter : IValueConverter
{
    private static readonly Dictionary<string, Brush> Cache = new();

    private static Brush BrushOf(string hex)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(hex, out var cached)) return cached;
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            Cache[hex] = brush;
            return brush;
        }
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var state = value is TaskState s ? s : TaskState.Queued;
        return BrushOf((parameter as string) switch
        {
            "status" => state switch
            {
                TaskState.Done => "#0F7B0F", TaskState.Running => "#0067C0",
                TaskState.Paused => "#C25010", TaskState.Error => "#C42B1C", _ => "#8A8A8A"
            },
            "progress" => state switch
            {
                TaskState.Done => "#0F7B0F", TaskState.Paused => "#C25010",
                TaskState.Error => "#C42B1C", TaskState.Cancelled => "#9A9A9A", _ => "#0067C0"
            },
            "glyph" => state switch
            {
                TaskState.Done => "#0F7B0F", TaskState.Error => "#C42B1C",
                TaskState.Paused => "#C25010", _ => "#0067C0"
            },
            "glyphbg" => state switch
            {
                TaskState.Done => "#E6F4E6", TaskState.Error => "#FCE9E7",
                TaskState.Paused => "#FDF0E7", _ => "#E8F1FB"
            },
            _ => "#8A8A8A"
        });
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class StateVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var state = value is TaskState s ? s : TaskState.Queued;
        bool visible = (parameter as string) switch
        {
            "pause" => state is TaskState.Running or TaskState.Queued,
            "resume" => state is TaskState.Paused or TaskState.Error or TaskState.Cancelled,
            "open" => state == TaskState.Done,
            _ => false
        };
        return visible ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class BoolVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
