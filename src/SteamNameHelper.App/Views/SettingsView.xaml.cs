using System.IO;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using SteamNameHelper.App.Services;

namespace SteamNameHelper.App.Views;

/// <summary>设置页。</summary>
public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        LoadLogo();
    }

    /// <summary>
    /// 关于区 logo 从嵌入资源代码加载（不走 XAML 资源转换，v1.3.2 教训）；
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
                return;
            }

            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 256;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            AboutLogoImage.Source = image;
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex, "SettingsView.LoadLogo");
        }
    }
}
