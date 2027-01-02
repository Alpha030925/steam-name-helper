using System.Windows;
using SteamNameHelper.App.Services;

namespace SteamNameHelper.App;

/// <summary>应用入口：构造最早注册崩溃日志；--repair 后台修复后退出，否则打开主窗口。</summary>
public partial class App : Application
{
    public App()
    {
        CrashLog.Register(this);
        InitializeComponent();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (SmokeTest.Detect(e.Args))
        {
            // CI 启动冒烟门禁：加载全部窗口/视图/对话框后按结果退出。
            // 用 Environment.Exit 而非 Shutdown：自包含单文件在 WPF
            // 收尾阶段曾异常退出码，冒烟结果以加载成败为准直接落码。
            Environment.Exit(SmokeTest.Run());
            return;
        }
        if (e.Args.Any(arg => string.Equals(
                arg, "--task-selftest", StringComparison.OrdinalIgnoreCase)))
        {
            // CI 验证：真实注册、查询并删除临时计划任务。
            Environment.Exit(AutoRepairService.RunTaskSelfTest());
            return;
        }
        if (e.Args.Any(arg => string.Equals(
                arg, AutoRepairService.RepairArgument, StringComparison.OrdinalIgnoreCase)))
        {
            // 计划任务触发：在后台恢复被覆盖的中文名称，日志写入 repair.log，不显示窗口。
            AutoRepairService.RunHeadlessRepair();
            Shutdown();
            return;
        }

        new MainWindow().Show();
    }
}
