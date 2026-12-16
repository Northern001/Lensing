using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace Lensing.App;

/// <summary>
/// Translates static UI text when a window is loaded. The app restarts on a
/// language change, so one pass per window is enough; dynamic strings are
/// wrapped with Loc.T at their source.
/// </summary>
public static class UiLocalizer
{
    private static bool _attached;

    public static void Attach()
    {
        if (_attached) return;
        _attached = true;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnWindowLoaded));
    }

    private static void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (!Loc.NeedsTranslation || sender is not Window window) return;
        window.Title = Loc.T(window.Title);
        TranslateTree(window);
    }

    private static void TranslateTree(DependencyObject root)
    {
        if (root is FrameworkElement element)
            Translate(element);

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
            TranslateTree(VisualTreeHelper.GetChild(root, i));
    }

    private static void Translate(FrameworkElement element)
    {
        switch (element)
        {
            case TextBlock text when !string.IsNullOrEmpty(text.Text) &&
                                     !HasBinding(text, TextBlock.TextProperty):
                text.Text = Loc.T(text.Text);
                break;
            case ContentControl content when content.Content is string s &&
                                             !HasBinding(content, ContentControl.ContentProperty):
                content.Content = Loc.T(s);
                break;
            case HeaderedContentControl headered when headered.Header is string header &&
                                                      !HasBinding(headered, HeaderedContentControl.HeaderProperty):
                headered.Header = Loc.T(header);
                break;
            case HeaderedItemsControl headered when headered.Header is string header &&
                                                    !HasBinding(headered, HeaderedItemsControl.HeaderProperty):
                headered.Header = Loc.T(header);
                break;
        }

        if (element.ToolTip is string tip)
            element.ToolTip = Loc.T(tip);

        // WPF-UI's ui:TextBox exposes PlaceholderText as a string property.
        PropertyInfo? placeholder = element.GetType().GetProperty("PlaceholderText",
            BindingFlags.Public | BindingFlags.Instance);
        if (placeholder?.PropertyType == typeof(string) && placeholder.CanRead && placeholder.CanWrite)
        {
            string? value = placeholder.GetValue(element) as string;
            if (!string.IsNullOrEmpty(value))
                placeholder.SetValue(element, Loc.T(value));
        }
    }

    private static bool HasBinding(DependencyObject target, DependencyProperty property)
        => BindingOperations.GetBindingExpression(target, property) != null
           || BindingOperations.GetBindingExpressionBase(target, property) != null;
}

/// <summary>MessageBox helper so English UI also translates dialog text.</summary>
public static class Msg
{
    public static MessageBoxResult Show(string text)
        => MessageBox.Show(Loc.T(text));

    public static MessageBoxResult Show(string text, string caption)
        => MessageBox.Show(Loc.T(text), Loc.T(caption));

    public static MessageBoxResult Show(string text, string caption, MessageBoxButton button)
        => MessageBox.Show(Loc.T(text), Loc.T(caption), button);

    public static MessageBoxResult Show(string text, string caption, MessageBoxButton button,
        MessageBoxImage image)
        => MessageBox.Show(Loc.T(text), Loc.T(caption), button, image);

    public static MessageBoxResult Show(Window owner, string text, string caption,
        MessageBoxButton button, MessageBoxImage image)
        => MessageBox.Show(owner, Loc.T(text), Loc.T(caption), button, image);
}
