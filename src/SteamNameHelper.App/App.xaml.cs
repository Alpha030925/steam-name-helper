using System.Windows;
using SteamNameHelper.App.Services;

namespace SteamNameHelper.App;

/// <summary>应用入口：构造最早注册崩溃日志，再初始化界面资源。</summary>
public partial class App : Application
{
    public App()
    {
        CrashLog.Register(this);
        InitializeComponent();
    }
}
