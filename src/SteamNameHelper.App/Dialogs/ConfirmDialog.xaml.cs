using System.Windows;
using Wpf.Ui.Controls;

namespace SteamNameHelper.App.Dialogs;

/// <summary>通用确认对话框：标题、说明与确认按钮文案由调用方传入。</summary>
public partial class ConfirmDialog : FluentWindow
{
    public ConfirmDialog(string title, string message, string confirmText, bool isDanger = false)
    {
        InitializeComponent();
        Title = title;
        HeadingText.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
        if (isDanger)
        {
            // 危险操作统一使用设计令牌危险色 #DC2626。
            ConfirmButton.Background =
                (System.Windows.Media.Brush)FindResource("DangerBrush");
            ConfirmButton.Foreground = System.Windows.Media.Brushes.White;
        }
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e) => DialogResult = true;

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
