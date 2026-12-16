using System.Windows;

namespace Lensing.App;

/// <summary>应用内提示框（与主界面同款 Fluent 风格）：图标 + 消息 + 主/次按钮，替代系统 MessageBox。</summary>
public partial class MessageDialog : Wpf.Ui.Controls.FluentWindow
{
    public MessageDialog(string message, string confirmText, string? cancelText = null,
        string glyph = "\uE72C", string title = "Lensing")
    {
        InitializeComponent();
        TitleBarControl.Title = title;
        Title = title;
        MessageText.Text = Loc.T(message);
        ConfirmButton.Content = Loc.T(confirmText);
        if (string.IsNullOrEmpty(cancelText))
            CancelButton.Visibility = Visibility.Collapsed;
        else
            CancelButton.Content = Loc.T(cancelText);
        IconGlyph.Text = glyph;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
