using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace SteamNameHelper.App.Services;

/// <summary>
/// 崩溃日志：启动最早阶段注册全局异常处理，异常追加写入数据目录下的 crash.log。
/// 写日志本身失败时静默吞掉，绝不再抛，避免掩盖原始异常。
/// </summary>
public static class CrashLog
{
    private static readonly object Gate = new();
    private static int _dialogShown;

    /// <summary>
    /// 应用数据目录：%LocalAppData%\SteamNameHelper；
    /// 环境变量 STEAMNAMEHELPER_DATA_DIR 可覆盖（CI 冒烟隔离用）。
    /// </summary>
    public static string DataDirectory { get; } =
        Environment.GetEnvironmentVariable("STEAMNAMEHELPER_DATA_DIR") is { Length: > 0 } overrideDir
            ? overrideDir
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SteamNameHelper");

    public static string CrashLogPath => Path.Combine(DataDirectory, "crash.log");

    /// <summary>当前版本号（如 v1.0.1），从程序集版本读取，与 csproj 的 Version 同步。</summary>
    public static string AppVersion =>
        Assembly.GetExecutingAssembly().GetName().Version is { } version
            ? $"v{version.Major}.{version.Minor}.{version.Build}"
            : "未知";

    /// <summary>在 App 构造最早期调用，注册三类全局异常处理。</summary>
    public static void Register(Application app)
    {
        app.DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Write(e.Exception, "DispatcherUnhandledException");
        if (SmokeTest.IsSmokeMode)
        {
            // 冒烟模式：界面异常即门禁失败，不弹窗、直接以非零码退出。
            e.Handled = true;
            Application.Current?.Shutdown(1);
            return;
        }

        // 记录后保持运行，避免一次界面异常直接白屏退出；仅首次弹窗提示，避免刷屏。
        e.Handled = true;
        if (Interlocked.Exchange(ref _dialogShown, 1) == 0)
        {
            try
            {
                MessageBox.Show(
                    $"程序遇到未预期错误，已记录到崩溃日志：\n{CrashLogPath}\n\n{e.Exception.Message}",
                    "SteamNameHelper",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            catch
            {
                // 弹窗失败不影响主流程。
            }
        }
    }

    private static void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            Write(ex, "AppDomain.UnhandledException");
        }
        else
        {
            Write(new Exception($"非 Exception 异常对象：{e.ExceptionObject}"), "AppDomain.UnhandledException");
        }
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Write(e.Exception, "TaskScheduler.UnobservedTaskException");
        e.SetObserved();
    }

    /// <summary>追加写入一条崩溃记录；任何失败都静默吞掉。</summary>
    public static void Write(Exception exception, string source)
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            var text =
                $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}] 来源：{source}{Environment.NewLine}" +
                $"应用版本：{AppVersion}；操作系统：{RuntimeInformation.OSDescription}（{Environment.OSVersion}）{Environment.NewLine}" +
                $"异常类型：{exception.GetType().FullName}{Environment.NewLine}" +
                $"消息：{exception.Message}{Environment.NewLine}" +
                $"堆栈：{Environment.NewLine}{exception.StackTrace}{Environment.NewLine}" +
                new string('-', 72) + Environment.NewLine;
            lock (Gate)
            {
                File.AppendAllText(CrashLogPath, text);
            }
        }
        catch
        {
            // 写崩溃日志失败不能再抛。
        }
    }
}
