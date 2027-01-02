using System.Runtime.InteropServices;
using System.Security.Principal;
using System.IO;
using SteamNameHelper.Core;

namespace SteamNameHelper.App.Services;

/// <summary>
/// 固定显示中文名：自动修复被 Steam 覆盖的汉化名。
/// 开启时注册两个用户级计划任务（无需管理员权限）：登录触发
/// （延迟 1 分钟）+ 每 6 小时定时兜底（Steam 进程退出无可靠事件源，
/// 定时检查覆盖该场景）；
/// 任务以 --repair 在后台运行本程序：扫描后仅恢复曾应用汉化但已被覆盖的名称
/// （尊重自定义译名/显示模式/简繁设置），日志写入 repair.log，运行完成后退出，不保持后台运行。
/// 关闭时删除计划任务。每次开启都以当前 exe 路径重注册，路径变化自动更新。
/// </summary>
public static class AutoRepairService
{
    public const string TaskName = "SteamNameHelperAutoRepair";
    public const string PeriodicTaskName = "SteamNameHelperAutoRepairPeriodic";
    public const string RepairArgument = "--repair";

    public static string RepairLogPath => Path.Combine(CrashLog.DataDirectory, "repair.log");

    /// <summary>
    /// 注册/更新计划任务。成功返回 null，失败返回可读错误信息。
    /// 使用 Task Scheduler COM 接口以当前用户交互令牌注册用户级任务：
    /// schtasks.exe /Create /SC ONLOGON 在部分系统上因缺少显式用户主体
    /// 返回「拒绝访问」（v2.1.0 用户实测），COM 接口显式指定主体与
    /// 登录类型，不依赖命令行参数解析，含空格的程序路径亦无引号问题。
    /// </summary>
    public static string? RegisterTask() => RegisterTasks(TaskName, PeriodicTaskName);

    /// <summary>删除计划任务。任务不存在视为成功。</summary>
    public static string? UnregisterTask() => UnregisterTasks(TaskName, PeriodicTaskName);

    /// <summary>计划任务是否已注册（两个任务均存在）。</summary>
    public static bool TasksRegistered() =>
        TaskExists(TaskName) && TaskExists(PeriodicTaskName);

    /// <summary>
    /// CI 自检（--task-selftest）：以临时任务名真实注册、查询、删除，
    /// 验证当前系统可完成用户级计划任务注册。返回进程退出码。
    /// </summary>
    public static int RunTaskSelfTest()
    {
        const string logon = "SteamNameHelperSelfTestLogon";
        const string periodic = "SteamNameHelperSelfTestPeriodic";
        try
        {
            // 删除不存在的任务必须视为成功，覆盖用户关闭或重开时的实际场景。
            UnregisterTasks(logon, periodic);
            string? error = RegisterTasks(logon, periodic);
            if (error is not null)
            {
                Console.Error.WriteLine("task-selftest register failed: " + error);
                return 1;
            }

            if (!TaskExists(logon) || !TaskExists(periodic))
            {
                Console.Error.WriteLine("task-selftest query failed: task not found");
                return 1;
            }

            error = UnregisterTasks(logon, periodic);
            // 重复删除已不存在的任务同样必须成功。
            error ??= UnregisterTasks(logon, periodic);
            if (error is not null || TaskExists(logon) || TaskExists(periodic))
            {
                Console.Error.WriteLine("task-selftest delete failed: " + error);
                return 1;
            }

            Console.WriteLine("task-selftest OK");
            return 0;
        }
        finally
        {
            UnregisterTasks(logon, periodic);
        }
    }

    private static string? RegisterTasks(string logonName, string periodicName)
    {
        string exePath = Environment.ProcessPath ?? string.Empty;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return "无法确定程序路径，计划任务未注册。";
        }

        try
        {
            using var service = new TaskSchedulerService();
            service.Delete(logonName);
            service.Delete(periodicName);
            service.Register(logonName, exePath, logonTrigger: true);
            service.Register(periodicName, exePath, logonTrigger: false);
            return service.Exists(logonName) && service.Exists(periodicName)
                ? null
                : "计划任务注册后查询不到，请重试。";
        }
        catch (Exception ex)
        {
            return $"计划任务注册失败：{CleanMessage(ex.Message)}。请确认当前账户可创建计划任务后重试。";
        }
    }

    private static string? UnregisterTasks(string logonName, string periodicName)
    {
        try
        {
            using var service = new TaskSchedulerService();
            service.Delete(logonName);
            service.Delete(periodicName);
            return null;
        }
        catch (Exception ex)
        {
            return $"计划任务删除失败：{CleanMessage(ex.Message)}。请重试。";
        }
    }

    private static string CleanMessage(string message) =>
        System.Text.RegularExpressions.Regex.Replace(
            message, @"\s*[（(]0x[0-9A-Fa-f]+[）)]", string.Empty).Trim().TrimEnd('。');

    private static bool TaskExists(string name)
    {
        try
        {
            using var service = new TaskSchedulerService();
            return service.Exists(name);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Task Scheduler COM（Schedule.Service）晚绑定封装。
    /// 枚举值取自任务计划程序 API：TASK_TRIGGER_TIME=1、TASK_TRIGGER_LOGON=9、
    /// TASK_ACTION_EXEC=0、TASK_CREATE_OR_UPDATE=6、
    /// TASK_LOGON_INTERACTIVE_TOKEN=3、TASK_RUNLEVEL_LUA=0。
    /// </summary>
    private sealed class TaskSchedulerService : IDisposable
    {
        private readonly dynamic _service;
        private readonly dynamic _folder;
        private readonly string _userId;

        public TaskSchedulerService()
        {
            Type type = Type.GetTypeFromProgID("Schedule.Service")
                ?? throw new InvalidOperationException("系统任务计划程序服务不可用");
            _service = Activator.CreateInstance(type)
                ?? throw new InvalidOperationException("系统任务计划程序服务不可用");
            _service.Connect();
            _folder = _service.GetFolder("\\");
            _userId = WindowsIdentity.GetCurrent().Name;
        }

        public void Register(string name, string exePath, bool logonTrigger)
        {
            dynamic task = _service.NewTask(0);
            task.RegistrationInfo.Description =
                "SteamNameHelper 固定显示中文名：检查并恢复被 Steam 更新覆盖的中文名称。";
            task.Principal.UserId = _userId;
            task.Principal.LogonType = 3; // TASK_LOGON_INTERACTIVE_TOKEN
            task.Principal.RunLevel = 0; // TASK_RUNLEVEL_LUA，用户级权限
            task.Settings.Enabled = true;
            task.Settings.StartWhenAvailable = true;
            task.Settings.ExecutionTimeLimit = "PT30M";
            task.Settings.MultipleInstances = 2; // TASK_INSTANCES_IGNORE_NEW

            dynamic trigger = task.Triggers.Create(logonTrigger ? 9 : 1);
            trigger.Enabled = true;
            if (logonTrigger)
            {
                trigger.UserId = _userId;
                trigger.Delay = "PT1M";
            }
            else
            {
                trigger.StartBoundary =
                    DateTime.Now.AddMinutes(5).ToString("yyyy-MM-ddTHH:mm:ss");
                trigger.Repetition.Interval = "PT6H";
                trigger.Repetition.StopAtDurationEnd = false;
            }

            dynamic action = task.Actions.Create(0); // TASK_ACTION_EXEC
            action.Path = exePath;
            action.Arguments = RepairArgument;
            action.WorkingDirectory = Path.GetDirectoryName(exePath) ?? string.Empty;

            // TASK_CREATE_OR_UPDATE=6：同名任务更新为当前程序路径。
            _folder.RegisterTaskDefinition(name, task, 6, _userId, null, 3, null);
        }

        public bool Exists(string name)
        {
            try
            {
                _ = _folder.GetTask(name);
                return true;
            }
            catch (Exception ex) when (IsNotFound(ex))
            {
                return false;
            }
        }

        public void Delete(string name)
        {
            if (!Exists(name))
            {
                return;
            }

            try
            {
                _folder.DeleteTask(name, 0);
            }
            catch (Exception ex) when (IsNotFound(ex))
            {
                // 任务已不存在，删除视为成功，保证关闭与重开流程幂等。
                // 晚绑定 COM 调用可能把错误包装为其他异常类型，按错误码与消息判定。
            }
        }

        private static bool IsNotFound(Exception ex) =>
            ex.HResult == unchecked((int)0x80070002)
            || ex.Message.Contains("0x80070002", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains("cannot find the file", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains("找不到指定的文件", StringComparison.Ordinal)
            || (ex.InnerException is not null && IsNotFound(ex.InnerException));

        public void Dispose()
        {
            if (Marshal.IsComObject(_folder))
            {
                Marshal.FinalReleaseComObject(_folder);
            }

            if (Marshal.IsComObject(_service))
            {
                Marshal.FinalReleaseComObject(_service);
            }
        }
    }

    /// <summary>上次修复状态（读 repair.log 最后一行），供设置页展示。</summary>
    public static string LastRepairStatusText()
    {
        try
        {
            if (!File.Exists(RepairLogPath))
            {
                return "上次修复：暂无记录";
            }

            string? last = File.ReadLines(RepairLogPath)
                .LastOrDefault(line => !string.IsNullOrWhiteSpace(line));
            return string.IsNullOrWhiteSpace(last)
                ? "上次修复：暂无记录"
                : $"上次修复：{last.Trim()}";
        }
        catch
        {
            return "上次修复：暂无记录";
        }
    }

    /// <summary>
    /// 后台修复入口（--repair）：全程不显示窗口，结果追加写 repair.log。
    /// 只处理曾应用汉化但当前名已被覆盖的游戏；无覆盖则直接退出。
    /// </summary>
    public static void RunHeadlessRepair()
    {
        try
        {
            Directory.CreateDirectory(CrashLog.DataDirectory);
            var gateway = new CoreGateway(CrashLog.DataDirectory);
            AppSettings settings = gateway.LoadSettings();
            string? steamPath = SteamLocator.NormalizePath(settings.SteamPath)
                ?? SteamLocator.DetectSteamPath();
            if (string.IsNullOrWhiteSpace(steamPath) || !SteamPaths.IsValidSteamRoot(steamPath))
            {
                Log("未定位到有效 Steam 目录，跳过修复。");
                return;
            }

            Dictionary<uint, string> customNames = gateway.LoadCustomNames() ?? [];
            Dictionary<uint, AppliedRecord> appliedState = gateway.LoadAppliedState() ?? [];
            if (appliedState.Count == 0)
            {
                Log("无已应用汉化记录，跳过修复。");
                return;
            }

            ScanResult scan = CoreGateway.ScanLibrary(steamPath);
            var resolver = new NameResolver(customNames);
            var changes = new List<PlannedChange>();
            foreach (GameEntry game in scan.Games)
            {
                if (!appliedState.TryGetValue(game.AppId, out AppliedRecord? record))
                {
                    continue;
                }

                var (chinese, source) = resolver.ResolveChinese(game.AppId);
                if (chinese is null)
                {
                    continue;
                }

                string? english = game.EnglishName;
                if (string.IsNullOrWhiteSpace(english)
                    && BuiltInNames.TryGet(game.AppId, out BuiltInName builtIn))
                {
                    english = builtIn.English;
                }

                string displayName = NameResolver.FormatDisplayName(
                    chinese, english, settings.DisplayMode, settings.Script);
                bool overwritten =
                    !string.Equals(game.CurrentName, record.AppliedName, StringComparison.Ordinal)
                    && !game.CurrentName.Contains(displayName, StringComparison.Ordinal);
                if (!overwritten)
                {
                    continue;
                }

                var targets = new List<string>(2);
                if (game.Installed && !string.IsNullOrWhiteSpace(game.ManifestPath))
                {
                    targets.Add(game.ManifestPath);
                }

                if (game.InAppInfo && !string.IsNullOrWhiteSpace(game.AppInfoPath))
                {
                    targets.Add(game.AppInfoPath);
                }

                if (targets.Count > 0)
                {
                    changes.Add(new PlannedChange(
                        game.AppId, game.CurrentName, displayName, source, targets));
                }
            }

            if (changes.Count == 0)
            {
                Log("扫描完成，无需修复。");
                return;
            }

            var backupService = new BackupService(CrashLog.DataDirectory);
            var applyService = new ApplyService(backupService);
            ApplyResult result = applyService.Apply(changes, "固定显示中文名");
            if (result.Errors.Count > 0)
            {
                Log($"修复失败：{string.Join("；", result.Errors)}");
                return;
            }

            foreach (PlannedChange change in changes)
            {
                appliedState[change.AppId] = new AppliedRecord(
                    change.AppId,
                    appliedState[change.AppId].OriginalName,
                    change.NewName,
                    settings.DisplayMode,
                    DateTimeOffset.UtcNow);
            }

            gateway.SaveAppliedState(appliedState);
            IReadOnlyList<string> cleaned = backupService.CleanupOldBackups(settings.BackupRetentionCount);
            Log($"修复完成：已恢复 {result.ChangedGames} 款游戏" +
                (cleaned.Count > 0 ? $"，自动清理旧备份 {cleaned.Count} 份" : string.Empty) + "。");
        }
        catch (Exception ex)
        {
            Log($"修复异常：{ex.Message}");
            CrashLog.Write(ex, "AutoRepairService.RunHeadlessRepair");
        }
    }

    private static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(CrashLog.DataDirectory);
            File.AppendAllText(
                RepairLogPath,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch
        {
            // 日志写入失败不影响修复本身，亦不显示提示。
        }
    }
}
