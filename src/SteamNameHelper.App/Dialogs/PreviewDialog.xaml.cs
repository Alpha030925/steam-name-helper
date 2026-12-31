using System.Windows;
using SteamNameHelper.App.ViewModels;
using Wpf.Ui.Controls;

namespace SteamNameHelper.App.Dialogs;

/// <summary>汉化预览：逐项列出原名、新名、来源与目标文件，无法写入项标注原因并排除。</summary>
public partial class PreviewDialog : FluentWindow
{
    public PreviewDialog(IReadOnlyList<PreviewItem> items, bool isDemoMode)
    {
        InitializeComponent();
        PreviewGrid.ItemsSource = items;
        var writable = items.Count(item => item.CanWrite);
        SummaryText.Text =
            $"共勾选 {items.Count} 个游戏，其中 {writable} 个可写入" +
            (items.Count > writable ? $"，{items.Count - writable} 个已排除（见说明列）。" : "。") +
            "写入前将自动备份目标文件。";
        DemoInfoBar.IsOpen = isDemoMode;
        ConfirmButton.IsEnabled = writable > 0;
        ConfirmButton.Content = isDemoMode ? "模拟汉化" : "确认汉化";
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e) => DialogResult = true;

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
