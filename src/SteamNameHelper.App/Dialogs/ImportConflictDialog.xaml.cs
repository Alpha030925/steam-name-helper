using System.Windows;
using SteamNameHelper.App.ViewModels;
using Wpf.Ui.Controls;

namespace SteamNameHelper.App.Dialogs;

/// <summary>导入自定义译名冲突预览：覆盖冲突、跳过冲突或取消导入。</summary>
public partial class ImportConflictDialog : FluentWindow
{
    public ImportConflictDialog(IReadOnlyList<ConflictItem> conflicts)
    {
        InitializeComponent();
        ConflictGrid.ItemsSource = conflicts;
        SummaryText.Text =
            $"导入文件中有 {conflicts.Count} 条译名与现有自定义译名不同。请选择处理方式，其余无冲突条目将正常合并。";
    }

    public ImportConflictChoice Choice { get; private set; } = ImportConflictChoice.Cancel;

    private void OnOverwriteClick(object sender, RoutedEventArgs e)
    {
        Choice = ImportConflictChoice.OverwriteConflicts;
        DialogResult = true;
    }

    private void OnSkipClick(object sender, RoutedEventArgs e)
    {
        Choice = ImportConflictChoice.SkipConflicts;
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        Choice = ImportConflictChoice.Cancel;
        DialogResult = false;
    }
}
