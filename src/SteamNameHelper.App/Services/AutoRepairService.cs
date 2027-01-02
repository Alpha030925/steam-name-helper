using System.Diagnostics;
using System.IO;
using SteamNameHelper.Core;

namespace SteamNameHelper.App.Services;

/// <summary>
/// 一直固定中文名：自动修复被 Steam 覆盖的汉化名。
/// 开启时注册两个用户级计划任务（schtasks，无需管理员）：登录触发
/// （延迟 1 分钟）+ 每 6 小时定时兜底（Steam 进程退出无可靠事件源，
/// 定时检查覆盖该场景）；
/// 任务以 --repair 无界面运行本程序：扫描后只重刷「曾汉化但被覆盖」的游戏
/// （尊重自定义译名/显示模式/简繁设置），日志写 repair.log，跑完退出、不常驻。
/// 关闭时删除计划任务。每次开启都以当前 exe 路径重注册，路径变化自动更新。
/// </summary>
public static class AutoRepairService
{
    public const string TaskName = "SteamNameHelperAutoRepair";
    public const string PeriodicTaskName = "SteamNameHelperAutoRepairPeriodic";
    public const string RepairArgument = "--repair";

    public static string RepairLogPath => Path.Combine(CrashLog.DataDirectory, "repair.log");

    /// <summary>注册/更新计划任务。成功返回 null，失败返回错误信息。</summary>
    public static string? RegisterTask()
    {
        string exePath = Environment.ProcessPath ?? string.Empty;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return "无法确定程序路径，计划任务未注册。";
        }

        // /SC ONLOGON 登录触发，/DELAY 0001:00 延迟 1 分钟等 Steam 就绪，
        // /RL LIMITED 用户级权限，/F 覆盖同名任务（exe 路径变化时更新）。
        string? error = RunSchtasks(
            $"/Create /TN \"{TaskName}\" /TR \"\\\"{exePath}\\\" {RepairArgument}\" " +
            "/SC ONLOGON /DELAY 0001:00 /RL LIMITED /F");
        if (error is not null)
        {
            return error;
        }

        // 每 6 小时定时兜底：Steam 白天更新覆盖后，最迟 6 小时内自动修回。
        return RunSchtasks(
            $"/Create /TN \"{PeriodicTaskName}\" /TR \"\\\"{exePath}\\\" {RepairArgument}\" " +
            "/SC HOURLY /MO 6 /RL LIMITED /F");
    }

    /// <summary>删除计划任务。任务不存在视为成功。</summary>
    public static string? UnregisterTask()
    {
        string? first = DeleteTask(TaskName);
        string? second = DeleteTask(PeriodicTaskName);
        return first ?? second;
    }

    private static string? DeleteTask(string name)
    {
        string? error = RunSchtasks($"/Delete /TN \"{name}\" /F");
        return error is not null && error.Contains("cannot find", StringComparison.OrdinalIgnoreCase)
            ? null
            : error;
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

    private static string? RunSchtasks(string arguments)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using Process process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("schtasks 启动失败。");
            string output = process.StandardOutput.ReadToEnd();
            string error = process.StandardError.ReadToEnd();
            process.WaitForExit(15000);
            return process.ExitCode == 0
                ? null
                : $"schtasks 退出码 {process.ExitCode}：{(error + output).Trim()}";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// 无界面修复入口（--repair）：全程不弹窗，结果追加写 repair.log。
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
            ApplyResult result = applyService.Apply(changes, "自动修复（固定中文名）");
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
            Log($"修复完成：重刷 {result.ChangedGames} 个游戏" +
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
            // 日志写失败不影响修复本身，更不能弹窗打扰登录。
        }
    }
}
