using System.Windows.Controls;
using System.Windows.Input;
using SteamNameHelper.App.ViewModels;

namespace SteamNameHelper.App.Views;

/// <summary>游戏库页：列表、筛选与详情；双击行打开译名编辑对话框。</summary>
public partial class LibraryView : UserControl
{
    public LibraryView()
    {
        InitializeComponent();
    }

    private void OnGridMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is MainViewModel viewModel && viewModel.SelectedGame is not null)
        {
            viewModel.EditNameCommand.Execute(viewModel.SelectedGame);
        }
    }
}
