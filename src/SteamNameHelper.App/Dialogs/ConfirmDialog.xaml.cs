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
        DialogTitleBar.Title = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
        if (isDanger)
        {
            ConfirmButton.Appearance = ControlAppearance.Danger;
        }
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e) => DialogResult = true;

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
