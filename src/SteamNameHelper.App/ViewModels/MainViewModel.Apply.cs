using System.Windows;
using CommunityToolkit.Mvvm.Input;
using SteamNameHelper.App.Dialogs;
using SteamNameHelper.App.Services;
using SteamNameHelper.Core;
using Wpf.Ui.Controls;

namespace SteamNameHelper.App.ViewModels;

/// <summary>汉化应用、撤销上次应用与商店中文名查询。</summary>
public partial class MainViewModel
{
    private bool CanApplySelected() => !IsBusy && !IsQuerying && SelectedCount > 0;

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
        var dialog = new PreviewDialog(items, IsDemoMode)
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
            ShowInfo("无可写入项", "勾选项均无法写入（无译名、已汉化或无目标文件）。", InfoBarSeverity.Warning);
            return;
        }

        if (IsDemoMode)
        {
            AddLog($"演示模式模拟汉化 {writable.Count} 个游戏，未写入任何文件。");
            ShowInfo("演示模式", $"已模拟汉化 {writable.Count} 个游戏，未写入任何 Steam 文件。", InfoBarSeverity.Success);
            return;
        }

        if (!ConfirmIfSteamRunning("汉化"))
        {
            return;
        }

        var changes = writable.Select(item => item.Change!).ToList();
        await ExecuteApplyAsync(changes, $"一键汉化 {changes.Count} 个游戏", isUndo: false);
    }

    private PreviewItem BuildPreviewItem(GameRowViewModel row)
    {
        var targets = row.TargetFiles;
        string note;
        bool canWrite;
        PlannedChange? change = null;

        if (row.ChineseName is null)
        {
            note = "无译名，无法写入";
            canWrite = false;
        }
        else if (string.Equals(row.CurrentName, row.DisplayName, StringComparison.Ordinal))
        {
            note = "已是拟显示名称，无需写入";
            canWrite = false;
        }
        else if (!IsDemoMode && targets.Count == 0)
        {
            note = "无可写入目标文件，已排除";
            canWrite = false;
        }
        else
        {
            note = IsDemoMode ? "演示模式，仅模拟" : "可写入";
            canWrite = true;
            change = new PlannedChange(row.AppId, row.CurrentName, row.DisplayName, row.Source, targets);
        }

        return new PreviewItem
        {
            AppId = row.AppId,
            CurrentName = row.CurrentName,
            NewName = row.DisplayNameText,
            SourceText = row.SourceText,
            TargetFilesText = IsDemoMode ? "演示模式，不写入文件" : row.TargetFilesText,
            Note = note,
            CanWrite = canWrite,
            Change = change,
        };
    }

    private bool CanUndoLastApply() => !IsBusy && !IsQuerying && HasLastApply;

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
            ShowInfo("撤销失败", $"读取上次应用记录失败：{ex.Message}", InfoBarSeverity.Error);
            AddLog($"撤销失败，读取记录出错：{ex.Message}");
            UpdateLastApplyState();
            return;
        }

        if (batch is null || batch.Items.Count == 0)
        {
            ShowInfo("无可撤销记录", "没有上次应用记录。", InfoBarSeverity.Informational);
            UpdateLastApplyState();
            return;
        }

        var confirm = new ConfirmDialog(
            "撤销上次应用",
            $"将把 {batch.Items.Count} 个游戏的名称恢复为汉化前的原名（应用时间 {batch.AppliedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}）。写入前会自动备份当前文件。",
            "撤销")
        {
            Owner = Application.Current.MainWindow,
        };
        if (confirm.ShowDialog() != true)
        {
            return;
        }

        if (IsDemoMode)
        {
            AddLog($"演示模式模拟撤销 {batch.Items.Count} 个游戏，未写入任何文件。");
            ShowInfo("演示模式", "已模拟撤销，未写入任何 Steam 文件。", InfoBarSeverity.Success);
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
        await ExecuteApplyAsync(changes, $"撤销上次应用 {changes.Count} 个游戏", isUndo: true);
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

            AddLog($"{description}：成功 {result.ChangedGames} 个" +
                (result.BackupId is null ? "。" : $"，备份 {result.BackupId}。"));
            RefreshBackups();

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
                    AddLog("已撤销上次应用并清除记录。");
                }
                else
                {
                    AddLog("撤销存在错误，保留上次应用记录以便重试。");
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
                    $"已成功处理 {result.ChangedGames} 个游戏。" +
                    (result.BackupId is null ? string.Empty : "写入前备份已保存在备份管理中。"),
                    InfoBarSeverity.Success);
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

    private bool CanQueryStore() => !IsBusy && !IsQuerying;

    [RelayCommand(CanExecute = nameof(CanQueryStore))]
    private async Task QueryStoreAsync()
    {
        if (IsDemoMode)
        {
            ShowInfo("演示模式", "演示模式下不查询商店中文名。", InfoBarSeverity.Informational);
            AddLog("演示模式下跳过商店查询。");
            return;
        }

        var targets = _allRows
            .Where(row => row.ChineseName is null)
            .Select(row => row.AppId)
            .Distinct()
            .ToList();
        if (targets.Count == 0)
        {
            ShowInfo("无需查询", _allRows.Count == 0
                ? "请先扫描游戏库。"
                : "当前游戏均已有译名，无需查询商店。", InfoBarSeverity.Informational);
            return;
        }

        _storeQueryCts = new CancellationTokenSource();
        IsQuerying = true;
        StoreProgressValue = 0;
        StoreProgressMax = targets.Count;
        StoreProgressText = $"正在查询商店中文名 0/{targets.Count}";
        AddLog($"开始查询商店中文名：共 {targets.Count} 个无译名游戏。");
        try
        {
            var progress = new Progress<StoreQueryProgress>(report =>
            {
                StoreProgressValue = report.Completed;
                StoreProgressMax = Math.Max(1, report.Total);
                StoreProgressText = $"正在查询商店中文名 {report.Completed}/{report.Total}（AppId {report.CurrentAppId}）";
            });
            using var client = new StoreNameClient();
            var found = await client.GetChineseNamesAsync(targets, progress, _storeQueryCts.Token);
            foreach (var pair in found)
            {
                _storeCache[pair.Key] = pair.Value;
            }

            _gateway.SaveStoreCache(_storeCache);
            RefreshRows();
            AddLog($"商店查询完成：获得 {found.Count} 个中文名。");
            ShowInfo("查询完成", $"获得 {found.Count} 个商店中文名，其余游戏商店未提供中文名。", InfoBarSeverity.Success);
        }
        catch (OperationCanceledException)
        {
            AddLog("商店查询已取消。");
            ShowInfo("查询已取消", "商店中文名查询已取消，已有数据不受影响。", InfoBarSeverity.Warning);
        }
        catch (Exception ex)
        {
            AddLog($"商店查询失败：{ex.Message}");
            ShowInfo("查询失败", $"商店中文名查询失败：{ex.Message}。其他功能不受影响。", InfoBarSeverity.Error);
        }
        finally
        {
            IsQuerying = false;
            StoreProgressText = string.Empty;
            _storeQueryCts.Dispose();
            _storeQueryCts = null;
        }
    }

    private bool CanCancelStoreQuery() => IsQuerying;

    [RelayCommand(CanExecute = nameof(CanCancelStoreQuery))]
    private void CancelStoreQuery()
    {
        _storeQueryCts?.Cancel();
        AddLog("正在取消商店查询…");
    }
}
