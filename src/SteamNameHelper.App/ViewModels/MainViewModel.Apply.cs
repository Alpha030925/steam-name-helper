using System.Windows;
using CommunityToolkit.Mvvm.Input;
using SteamNameHelper.App.Dialogs;
using SteamNameHelper.App.Services;
using SteamNameHelper.Core;
using Wpf.Ui.Controls;

namespace SteamNameHelper.App.ViewModels;

/// <summary>汉化与撤销。</summary>
public partial class MainViewModel
{
    private bool CanApplySelected() => !IsBusy && SelectedCount > 0;

    [RelayCommand(CanExecute = nameof(CanApplySelected))]
    private async Task ApplySelectedAsync()
    {
        var selected = _allRows.Where(row => row.IsSelected).ToList();
        if (selected.Count == 0)
        {
            ShowInfo("未勾选游戏", "请先勾选需要汉化的游戏。", InfoBarSeverity.Warning);
            return;
        }

        var items = selected.Select(BuildPreviewItem).ToList();
        var writable = items.Where(item => item.CanWrite).ToList();
        var dialog = new PreviewDialog(items)
        {
            Owner = Application.Current.MainWindow,
        };
        if (dialog.ShowDialog() != true)
        {
            AddLog("已取消汉化预览。");
            return;
        }

        if (writable.Count == 0)
        {
            ShowInfo("无可写入项", "勾选项均无法写入。", InfoBarSeverity.Warning);
            return;
        }

        if (!ConfirmIfSteamRunning("汉化"))
        {
            return;
        }

        var changes = writable.Select(item => item.Change!).ToList();
        await ExecuteApplyAsync(changes, DescribeChanges("汉化", changes), isUndo: false);
    }

    private PreviewItem BuildPreviewItem(GameRowViewModel row)
    {
        var targets = row.TargetFiles;
        string note;
        bool canWrite;
        PlannedChange? change = null;

        if (row.ChineseName is null)
        {
            note = "未汉化，无法写入";
            canWrite = false;
        }
        else if (string.Equals(row.CurrentName, row.DisplayName, StringComparison.Ordinal))
        {
            note = "已是拟显示名称，无需写入";
            canWrite = false;
        }
        else if (targets.Count == 0)
        {
            note = "无可写入目标文件，已排除";
            canWrite = false;
        }
        else
        {
            note = "可写入";
            canWrite = true;
            change = new PlannedChange(row.AppId, row.CurrentName, row.DisplayName, row.Source, targets);
        }

        return new PreviewItem
        {
            AppId = row.AppId,
            CurrentName = row.CurrentName,
            NewName = row.DisplayNameText,
            SourceText = row.SourceText,
            TargetFilesText = row.TargetFilesText,
            Note = note,
            CanWrite = canWrite,
            Change = change,
        };
    }

    private bool CanUndoLastApply() => !IsBusy && HasLastApply;

    [RelayCommand(CanExecute = nameof(CanUndoLastApply))]
    private async Task UndoLastApplyAsync()
    {
        LastApplyBatch? batch;
        try
        {
            batch = _lastApplyStore.Load();
        }
        catch (Exception ex)
        {
            ShowInfo("撤销失败", $"读取撤销记录失败：{ex.Message}", InfoBarSeverity.Error);
            AddLog($"撤销失败，读取记录出错：{ex.Message}");
            UpdateLastApplyState();
            return;
        }

        if (batch is null || batch.Items.Count == 0)
        {
            ShowInfo("无可撤销记录", "没有撤销记录。", InfoBarSeverity.Informational);
            UpdateLastApplyState();
            return;
        }

        var undoNames = string.Join("、", batch.Items.Take(3).Select(item => item.AppliedName));
        var undoSummary = batch.Items.Count > 3
            ? $"{undoNames} 等 {batch.Items.Count} 款游戏"
            : $"{undoNames}，共 {batch.Items.Count} 款游戏";
        var confirm = new ConfirmDialog(
            "撤销",
            $"将撤销{undoSummary}的汉化名称，恢复为汉化前的原名。" +
            $"{Environment.NewLine}应用时间 {batch.AppliedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}。" +
            $"{Environment.NewLine}写入前会自动备份当前文件。",
            "撤销")
        {
            Owner = Application.Current.MainWindow,
        };
        if (confirm.ShowDialog() != true)
        {
            return;
        }

        if (!ConfirmIfSteamRunning("撤销"))
        {
            return;
        }

        var changes = batch.Items
            .Select(item => new PlannedChange(
                item.AppId,
                item.AppliedName,
                item.OriginalName,
                NameSource.None,
                item.TargetFiles))
            .ToList();
        await ExecuteApplyAsync(changes, DescribeChanges("撤销", changes), isUndo: true);
    }

    /// <summary>备份描述带具体游戏名：最多列 3 款，其余以「等」收尾，完整明细在 manifest 中。</summary>
    private static string DescribeChanges(string action, IReadOnlyList<PlannedChange> changes)
    {
        var names = string.Join("、", changes.Take(3).Select(change => change.NewName));
        var suffix = changes.Count > 3 ? " 等" : string.Empty;
        return $"{action} {changes.Count} 款游戏：{names}{suffix}";
    }

    /// <summary>Steam 运行中时弹出风险警告，返回是否继续。</summary>
    private bool ConfirmIfSteamRunning(string action)
    {
        if (!SteamLocator.IsSteamRunning())
        {
            return true;
        }

        var dialog = new ConfirmDialog(
            "Steam 正在运行",
            $"检测到 Steam 客户端正在运行。继续{action}可能因文件占用写入失败，或被 Steam 退出时覆盖。建议先退出 Steam 再操作。是否仍要继续？",
            "仍要继续",
            isDanger: true)
        {
            Owner = Application.Current.MainWindow,
        };
        var proceed = dialog.ShowDialog() == true;
        AddLog(proceed
            ? $"Steam 运行中，用户选择继续{action}。"
            : $"Steam 运行中，用户取消{action}。");
        return proceed;
    }

    /// <summary>
    /// 执行写入并维护已应用状态与上次应用记录。
    /// 写入后重扫，以重扫结果逐项核实成功项，避免部分失败时误记状态。
    /// </summary>
    private async Task ExecuteApplyAsync(IReadOnlyList<PlannedChange> changes, string description, bool isUndo)
    {
        IsBusy = true;
        BusyText = isUndo ? "正在撤销…" : "正在写入汉化名称…";
        try
        {
            var result = await Task.Run(() => _applyService.Apply(changes, description));
            foreach (var error in result.Errors)
            {
                AddLog($"写入错误：{error}");
            }

            // 日志聚合：批量操作只记一行汇总（成功/失败数），失败逐条
            // 已在上方保留；不再逐款刷行淹没日志。复制日志同口径。
            AddLog($"{description}：成功 {result.ChangedGames} 个" +
                (result.Errors.Count > 0 ? $"，失败 {result.Errors.Count} 项" : string.Empty) +
                (result.BackupId is null ? "。" : $"，备份 {result.BackupId}。"));
            RefreshBackups();
            CleanupBackups();

            // 重扫核实：仅把当前名确已变为新名的项记入已应用状态。
            IsBusy = false;
            BusyText = string.Empty;
            await ScanInternalAsync();
            var verified = changes
                .Where(change => _allRows.Any(row =>
                    row.AppId == change.AppId
                    && string.Equals(row.CurrentName, change.NewName, StringComparison.Ordinal)))
                .ToList();
            if (_allRows.Count == 0 && result.Errors.Count == 0)
            {
                // 重扫无数据（如库为空）时退回按无错误全量记录。
                verified = changes.ToList();
            }

            if (isUndo)
            {
                if (result.Errors.Count == 0)
                {
                    foreach (var change in changes)
                    {
                        _appliedState.Remove(change.AppId);
                    }

                    _lastApplyStore.Delete();
                    AddLog("已撤销并清除记录。");
                }
                else
                {
                    AddLog("撤销存在错误，保留撤销记录以便重试。");
                }
            }
            else if (verified.Count > 0)
            {
                var now = DateTimeOffset.UtcNow;
                foreach (var change in verified)
                {
                    _appliedState[change.AppId] = new AppliedRecord(
                        change.AppId, change.CurrentName, change.NewName, _displayMode, now);
                }

                _lastApplyStore.Save(new LastApplyBatch(
                    now,
                    verified.Select(change => new LastApplyItem(
                        change.AppId,
                        change.CurrentName,
                        change.NewName,
                        change.TargetFiles.ToList(),
                        change.Source.ToString())).ToList()));
            }

            SaveAppliedState();
            UpdateLastApplyState();
            RefreshRows();

            if (result.Errors.Count == 0)
            {
                ShowInfo(
                    isUndo ? "撤销完成" : "汉化完成",
                    $"已成功处理 {result.ChangedGames} 款游戏。" +
                    (result.BackupId is null ? string.Empty : "写入前备份已保存在备份管理中。"),
                    InfoBarSeverity.Success);
                if (!isUndo)
                {
                    MaybePromptAutoRepair();
                }
            }
            else
            {
                ShowInfo(
                    isUndo ? "撤销部分失败" : "汉化部分失败",
                    $"成功 {result.ChangedGames} 个，{result.Errors.Count} 项错误，详情见操作日志。",
                    InfoBarSeverity.Warning);
            }
        }
        catch (Exception ex)
        {
            ShowInfo(isUndo ? "撤销失败" : "汉化失败", ex.Message, InfoBarSeverity.Error);
            AddLog($"{description}失败：{ex.Message}");
            CrashLog.Write(ex, "MainViewModel.ExecuteApplyAsync");
        }
        finally
        {
            IsBusy = false;
            BusyText = string.Empty;
            UpdateEmptyState();
        }
    }

    /// <summary>首次汉化完成后引导开启「固定显示中文名」；记录用户选择，不重复提示。</summary>
    private void MaybePromptAutoRepair()
    {
        if (_autoRepairPromptShown || AutoRepairOnLogon)
        {
            return;
        }

        _autoRepairPromptShown = true;
        SaveSettings();
        var dialog = new ConfirmDialog(
            "固定显示中文名",
            "Steam 更新后，中文名称可能被官方名称覆盖。开启后，程序将在登录时及每 6 小时在后台检查一次，并恢复被覆盖的中文名称；检查完成后自动退出，不保持后台运行。是否现在开启？可在设置中随时开启或关闭。",
            "开启")
        {
            Owner = Application.Current.MainWindow,
        };
        if (dialog.ShowDialog() == true)
        {
            AutoRepairOnLogon = true;
        }
        else
        {
            AddLog("已跳过「固定显示中文名」引导，可在设置中开启。");
        }
    }

    private void SaveAppliedState()
    {
        try
        {
            _gateway.SaveAppliedState(_appliedState);
        }
        catch (Exception ex)
        {
            AddLog($"保存已应用状态失败：{ex.Message}");
        }
    }
}
