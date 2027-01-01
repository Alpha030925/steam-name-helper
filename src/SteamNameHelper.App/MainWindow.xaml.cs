using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media.Imaging;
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
        LoadLogo();
        Loaded += OnLoaded;
    }

    /// <summary>
    /// 标题栏 logo 从嵌入资源代码加载（不走 XAML 资源转换，v1.3.2 教训）；
    /// 加载失败只记日志、不影响启动。
    /// </summary>
    private void LoadLogo()
    {
        try
        {
            using Stream? stream = Assembly.GetExecutingAssembly()
                .GetManifestResourceStream("SteamNameHelper.App.Assets.logo.png");
            if (stream is null)
            {
                CrashLog.Write(new InvalidOperationException("标题栏 logo 嵌入资源缺失"),
                    "MainWindow.LoadLogo");
                return;
            }

            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            // 解码到显示尺寸的整数倍（22×8），再由 HighQuality 缩放收尾，
            // 避免 512 原图直接缩到 22 时圆角边缘锯齿；高 DPI 下仍足够清晰。
            image.DecodePixelWidth = 176;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            LogoImage.Source = image;
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex, "MainWindow.LoadLogo");
        }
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
