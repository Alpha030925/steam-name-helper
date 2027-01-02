using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SteamNameHelper.App.Dialogs;
using SteamNameHelper.App.ViewModels;
using SteamNameHelper.App.Views;
using SteamNameHelper.Core;

namespace SteamNameHelper.App.Services;

/// <summary>
/// Windows 启动冒烟测试（CI 发版门禁）：以 --smoke-test 启动时，
/// 在隔离数据目录下加载主窗口、全部视图与全部对话框并强制布局，
/// 全部成功写 smoke-result.txt 并以 0 退出；任一加载失败写 crash.log
/// 并以 1 退出。冒烟期间禁用更新检查、封面联网与自动扫描，
/// 不触碰真实用户数据与计划任务。
/// </summary>
public static class SmokeTest
{
    public const string SmokeArgument = "--smoke-test";

    /// <summary>是否冒烟模式：命令行参数或环境变量任一命中。</summary>
    public static bool IsSmokeMode { get; private set; }

    public static bool Detect(string[] args)
    {
        IsSmokeMode =
            args.Any(arg => string.Equals(arg, SmokeArgument, StringComparison.OrdinalIgnoreCase)) ||
            string.Equals(Environment.GetEnvironmentVariable("STEAMNAMEHELPER_SMOKE"), "1",
                StringComparison.Ordinal);
        return IsSmokeMode;
    }

    /// <summary>执行冒烟加载；返回进程退出码（0 通过 / 1 失败）。</summary>
    public static int Run()
    {
        var loaded = new List<string>();
        try
        {
            Directory.CreateDirectory(CrashLog.DataDirectory);
            Progress("start");
            var crashLogBefore = ReadCrashLogLength();

            // 主窗口（含游戏库/备份管理/操作日志/设置四视图的 BAML）。
            Progress("constructing MainWindow");
            var mainWindow = new MainWindow();
            Progress("showing MainWindow");
            mainWindow.Show();
            PumpDispatcher();
            loaded.Add("MainWindow(LibraryView/BackupsView/LogView/SettingsView)");

            // 逐页截图存数据目录，CI 上传 artifact 供人工核对控件外观：
            // 样式回归（如 v1.9.1 模板被顶掉）冒烟加载查不出，截图能查。
            CapturePageScreenshots(mainWindow);
            loaded.Add("screenshots");

            // 四个视图再独立构造一次，覆盖脱离主窗口的资源解析路径。
            Progress("constructing views");
            foreach (var view in new UserControl[]
                     {
                         new LibraryView(), new BackupsView(), new LogView(), new SettingsView(),
                     })
            {
                ForceLayout(view);
                loaded.Add(view.GetType().Name);
            }

            // 全部对话框：构造 + 强制布局（不显示，避免模态阻塞）。
            var row = new GameRowViewModel(new GameEntry
            {
                AppId = 570,
                CurrentName = "Smoke Test Game",
                EnglishName = "Smoke Test Game",
            });
            var dialogs = new Window[]
            {
                new ConfirmDialog("冒烟测试", "确认对话框加载", "确定"),
                new EditNameDialog(row, customName: null, hasCustom: false),
                new ImportConflictDialog(
                [
                    new ConflictItem { AppId = 570, ExistingName = "旧译名", ImportedName = "新译名" },
                ]),
                new PreviewDialog(
                [
                    new PreviewItem
                    {
                        AppId = 570,
                        CurrentName = "Smoke Test Game",
                        NewName = "冒烟测试游戏",
                        SourceText = "内置词表",
                        TargetFilesText = "appinfo",
                        Note = string.Empty,
                        CanWrite = true,
                    },
                ]),
            };
            foreach (var dialog in dialogs)
            {
                Progress("layout " + dialog.GetType().Name);
                dialog.Owner = mainWindow;
                dialog.Show();
                dialog.UpdateLayout();
                PumpDispatcher();
                CaptureWindowScreenshot(dialog, "dialog-" + dialog.GetType().Name);
                loaded.Add(dialog.GetType().Name);
                dialog.Close();
                PumpDispatcher();
            }

            PumpDispatcher();
            mainWindow.Close();
            PumpDispatcher();

            if (ReadCrashLogLength() > crashLogBefore)
            {
                throw new InvalidOperationException("冒烟期间 crash.log 出现新条目");
            }

            File.WriteAllText(
                Path.Combine(CrashLog.DataDirectory, "smoke-result.txt"),
                "SMOKE OK: " + string.Join(", ", loaded) + Environment.NewLine);
            return 0;
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex, "SmokeTest");
            try
            {
                File.WriteAllText(
                    Path.Combine(CrashLog.DataDirectory, "smoke-result.txt"),
                    $"SMOKE FAILED after [{string.Join(", ", loaded)}]: {ex}" + Environment.NewLine);
            }
            catch
            {
                // 结果文件写失败不掩盖原始失败。
            }

            return 1;
        }
    }

    private static void CaptureWindowScreenshot(Window window, string name)
    {
        var width = Math.Max(1, (int)Math.Ceiling(window.ActualWidth));
        var height = Math.Max(1, (int)Math.Ceiling(window.ActualHeight));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(
            Path.Combine(CrashLog.DataDirectory, $"smoke-{name}.png"));
        encoder.Save(stream);
        Progress("screenshot " + name);
    }

    private static void CapturePageScreenshots(Window window)
    {
        // v2.0.0 侧边栏导航：逐个勾选导航单选按钮切换四页再截图。
        var navNames = new[] { "NavLibrary", "NavBackups", "NavLog", "NavSettings" };
        var names = new[] { "library", "backups", "log", "settings" };
        for (var i = 0; i < names.Length; i++)
        {
            if (window.FindName(navNames[i]) is RadioButton nav)
            {
                nav.IsChecked = true;
            }

            window.UpdateLayout();
            PumpDispatcher();
            var width = Math.Max(1, (int)Math.Ceiling(window.ActualWidth));
            var height = Math.Max(1, (int)Math.Ceiling(window.ActualHeight));
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(
                Path.Combine(CrashLog.DataDirectory, $"smoke-{names[i]}.png"));
            encoder.Save(stream);
            Progress("screenshot " + names[i]);
        }
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                return match;
            }

            var nested = FindDescendant<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private static void Progress(string stage)
    {
        try
        {
            File.AppendAllText(
                Path.Combine(CrashLog.DataDirectory, "smoke-progress.txt"),
                stage + Environment.NewLine);
        }
        catch
        {
            // 进度日志失败不影响冒烟判定。
        }
    }

    private static void ForceLayout(FrameworkElement element)
    {
        element.Measure(new Size(900, 600));
        element.Arrange(new Rect(0, 0, 900, 600));
        element.UpdateLayout();
        PumpDispatcher();
    }

    private static void PumpDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static long ReadCrashLogLength()
    {
        try
        {
            var info = new FileInfo(CrashLog.CrashLogPath);
            return info.Exists ? info.Length : 0;
        }
        catch
        {
            return 0;
        }
    }
}
