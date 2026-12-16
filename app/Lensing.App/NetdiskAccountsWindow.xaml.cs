using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using WpfTextBox = Wpf.Ui.Controls.TextBox;

namespace Lensing.App;

public partial class NetdiskAccountsWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly Dictionary<string, TextBox> _boxes = new(StringComparer.OrdinalIgnoreCase);
    private readonly ScrollSmoother _smoother;
    private readonly ScrollBarFeel _feel;

    public Dictionary<string, string> Cookies { get; private set; }

    public NetdiskAccountsWindow(Dictionary<string, string> cookies)
    {
        InitializeComponent();
        AutomationProperties.SetAutomationId(this, "NetdiskAccountsWindow");
        TitleBarControl.Title = Loc.T("网盘登录");
        _smoother = new ScrollSmoother(Scroll);
        _feel = new ScrollBarFeel(Scroll);
        Cookies = new Dictionary<string, string>(cookies, StringComparer.OrdinalIgnoreCase);
        foreach (var service in PanServices.All)
            Rows.Children.Add(BuildRow(service));
    }

    private UIElement BuildRow(PanService service)
    {
        var card = new Border
        {
            Background = Brushes.White,
            BorderBrush = TaskItem.BrushOf("#E8E8E8"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 0, 0, 10)
        };

        var stack = new StackPanel();
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        head.Children.Add(new TextBlock
        {
            Text = Loc.T(service.Name),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = TaskItem.BrushOf("#2B2B2B"),
            VerticalAlignment = VerticalAlignment.Center
        });
        var hint = new TextBlock
        {
            Text = Loc.T(service.LoginHint),
            FontSize = 11,
            Foreground = TaskItem.BrushOf("#9A9A9A"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(8, 0, 8, 0)
        };
        Grid.SetColumn(hint, 1);
        head.Children.Add(hint);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        var web = new Button
        {
            Content = Loc.T("网页登录"),
            Style = (Style)FindResource("WebLoginButtonStyle"),
            Height = 28,
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(0, 0, 4, 0)
        };
        AutomationProperties.SetAutomationId(web, "WebLogin_" + service.Key);
        var clear = new Button
        {
            Content = Loc.T("清除"),
            Style = (Style)FindResource("ToolButtonStyle"),
            Height = 28,
            Padding = new Thickness(8, 0, 8, 0),
            Foreground = TaskItem.BrushOf("#6B6B6B"),
            FontSize = 12
        };
        AutomationProperties.SetAutomationId(clear, "Clear_" + service.Key);
        actions.Children.Add(web);
        actions.Children.Add(clear);
        Grid.SetColumn(actions, 2);
        head.Children.Add(actions);

        var box = new WpfTextBox
        {
            Height = 34,
            FontSize = 11,
            Margin = new Thickness(0, 10, 0, 0),
            PlaceholderText = Loc.T("粘贴浏览器 Cookie（可留空）"),
            Text = Cookies.TryGetValue(service.Key, out var saved) ? saved : ""
        };
        _boxes[service.Key] = box;
        AutomationProperties.SetAutomationId(box, "Account_" + service.Key);
        web.Click += (_, _) => OpenWebLogin(service, box);
        clear.Click += (_, _) => box.Text = "";

        stack.Children.Add(head);
        stack.Children.Add(box);
        card.Child = stack;
        return card;
    }

    private void OpenWebLogin(PanService service, WpfTextBox box)
    {
        var dialog = new NetdiskLoginWindow(service.Key, service.Name) { Owner = this };
        if (dialog.ShowDialog() == true &&
            App.Config.NetdiskCookies.TryGetValue(service.Key, out string? credential) &&
            !string.IsNullOrWhiteSpace(credential))
        {
            Cookies[service.Key] = credential;
            box.Text = credential;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        Cookies.Clear();
        foreach (var (key, box) in _boxes)
        {
            string value = SanitizeCookie(box.Text);
            if (value.Length > 0) Cookies[key] = value;
        }
        DialogResult = true;
    }

    internal static string SanitizeCookie(string value)
    {
        string text = (value ?? "").Replace("\r", "").Replace("\n", "").Trim();
        if (text.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase))
            text = text.Substring(7).Trim();
        return text;
    }
}
