using System.Windows;

namespace Lensing.App;

/// <summary>应用内确认框（与主界面同款 Fluent 风格），替代系统 MessageBox。</summary>
public partial class ConfirmDialog : Wpf.Ui.Controls.FluentWindow
{
    public ConfirmDialog(string title, string headline, IEnumerable<string> items,
        string hint, string confirmText)
    {
        InitializeComponent();
        TitleBarControl.Title = Loc.T(title);
        Title = Loc.T(title) + " · Lensing";
        HeadlineText.Text = headline;
        var list = items.ToList();
        var lines = list.Take(4).Select(x => "· " + x).ToList();
        if (list.Count > 4)
            lines.Add(Loc.F("… 等共 {0} 项", list.Count));
        ItemsText.Text = string.Join("\n", lines);
        HintText.Text = Loc.T(hint);
        CancelButton.Content = Loc.T("取消");
        ConfirmButton.Content = Loc.T(confirmText);
        var smoother = new ScrollSmoother(ItemsScroll, 40);
        _ = new ScrollBarFeel(ItemsScroll, smoother);
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
