using System.Windows;
using SteamNameHelper.App.Services;
using SteamNameHelper.App.ViewModels;
using Wpf.Ui.Controls;

namespace SteamNameHelper.App;

/// <summary>
/// 主窗口：构造仅初始化组件与 DataContext，保证首帧尽快显示；
/// 扫描等重活在 Loaded 后由 ViewModel 异步执行。
/// </summary>
public partial class MainWindow : FluentWindow
{
    private readonly MainViewModel _viewModel = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;
        Loaded += OnLoaded;
        Closed += (_, _) => _viewModel.Shutdown();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        try
        {
            await _viewModel.InitializeAsync();
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex, "MainWindow.OnLoaded");
        }
    }
}
